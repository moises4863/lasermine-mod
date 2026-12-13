using System.Drawing;
using System.Globalization;
using Vector3 = System.Numerics.Vector3;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace OtakkuLaserMine;

[MinimumApiVersion(381)]
public sealed class OtakkuLaserMine : BasePlugin, IPluginConfig<LaserMineConfig>
{
    public override string ModuleName => "Otakku Laser Mine";
    public override string ModuleAuthor => "Otakku";
    public override string ModuleVersion => "1.0.0";
    public LaserMineConfig Config { get; set; } = new();

    // Long enough to trace across the whole playable engine coordinate space.
    private const float WorldRayLength = 65536f;
    private const float MinBeamLength = 24f;
    private const int VisualOnlyExplosionFlags = 1 | 16 | 64; // No engine damage, decal or sound.
    private static readonly TraceOptions WorldTrace = new()
    {
        InteractsAs = Contents.Player,
        InteractsWith = Contents.Solid | Contents.StaticLevel | Contents.WorldGeometry | Contents.Window | Contents.CsgoMoveable,
        InteractsExclude = Contents.Player | Contents.Hitbox | Contents.Trigger
    };
    private static readonly TraceOptions SkyTrace = new()
    {
        InteractsAs = WorldTrace.InteractsAs,
        InteractsWith = WorldTrace.InteractsWith | Contents.Sky,
        InteractsExclude = WorldTrace.InteractsExclude
    };

    private readonly List<Mine> _mines = new();
    private readonly Dictionary<int, int> _inventory = new();
    private readonly Dictionary<int, PendingPlant> _pending = new();
    private Color _beamColor;
    private bool _roundEnded;
    private bool _precacheRequested;

    public void OnConfigParsed(LaserMineConfig config)
    {
        var model = config.ModelPath?.Trim().Replace('\\', '/') ?? "";
        if (model.EndsWith(".vmdl_c", StringComparison.OrdinalIgnoreCase))
            model = model[..^2];
        if (!model.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ||
            !model.EndsWith(".vmdl", StringComparison.OrdinalIgnoreCase) ||
            model.Split('/').Any(part => part is "" or "." or ".."))
        {
            Logger.LogWarning("ModelPath is invalid. Using the bundled mine model.");
            model = LaserMineConfig.DefaultModelPath;
        }
        config.ModelPath = model;
        config.PurchasePrice = Math.Clamp(config.PurchasePrice, 0, 1000000);
        config.MaxCarry = Math.Clamp(config.MaxCarry, 1, 20);
        config.PlantTeam = config.PlantTeam is 2 or 3 ? config.PlantTeam : 0;
        config.MaxMinesPerPlayer = Math.Clamp(config.MaxMinesPerPlayer, 1, 8);
        config.MaxMinesOnMap = Math.Clamp(config.MaxMinesOnMap, 1, 64);
        config.PlantDistance = Math.Clamp(config.PlantDistance, 32, 200);
        config.PlantSeconds = Math.Clamp(config.PlantSeconds, 0, 10);
        config.PlantMoveTolerance = Math.Clamp(config.PlantMoveTolerance, 4, 96);
        config.BeamWidth = Math.Clamp(config.BeamWidth, 0.1f, 8);
        config.ArmSeconds = Math.Clamp(config.ArmSeconds, 0, 10);
        config.PickupDistance = Math.Clamp(config.PickupDistance, 16, 160);
        config.MineHealth = Math.Clamp(config.MineHealth, 1, 10000);
        config.HudDistance = Math.Clamp(config.HudDistance, 0, 256);
        config.BlastRadius = Math.Clamp(config.BlastRadius, 24, 1024);
        config.BlastDamage = Math.Clamp(config.BlastDamage, 0, 10000);
        config.WallOffset = Math.Clamp(config.WallOffset, 0, 32);
        config.LaserEmitterClearance = Math.Clamp(config.LaserEmitterClearance, 0, 16);
        _beamColor = ParseColor(config.BeamColor);
        Config = config;
    }

    public override void Load(bool hotReload)
    {
        _beamColor = ParseColor(Config.BeamColor);
        RegisterListener<Listeners.OnServerPrecacheResources>(manifest =>
        {
            manifest.AddResource(Config.ModelPath);
            _precacheRequested = true;
        });
        RegisterListener<Listeners.OnTick>(CheckMines);
        RegisterListener<Listeners.OnEntityTakeDamagePre>(OnMineDamage);
        RegisterListener<Listeners.OnPlayerButtonsChanged>(OnUsePressed);
        RegisterListener<Listeners.OnMapEnd>(() =>
        {
            _precacheRequested = false;
            ResetPlayerState();
        });
        RegisterListener<Listeners.OnClientDisconnect>(slot => ResetPlayerState(slot));
        RegisterEventHandler<EventRoundStart>((_, _) =>
        {
            ResetPlayerState();
            _roundEnded = false;
            return HookResult.Continue;
        });
        RegisterEventHandler<EventRoundEnd>((_, _) =>
        {
            _roundEnded = true;
            ResetPlayerState();
            return HookResult.Continue;
        });
        RegisterEventHandler<EventPlayerTeam>((ev, _) =>
        {
            if (ev.Userid is { IsValid: true } player)
                ResetPlayerState(player.Slot);
            return HookResult.Continue;
        });
        RegisterEventHandler<EventPlayerDeath>((ev, _) =>
        {
            if (ev.Userid is { IsValid: true } player)
                _pending.Remove(player.Slot);
            return HookResult.Continue;
        });
        AddCommand("css_lm", Tr("command.buy"), Buy);
        AddCommand("css_lasermine", Tr("command.plant"), Plant);
        AddCommand("css_removemine", Tr("command.pickup"), PickUp);
    }

    public override void Unload(bool hotReload) => ResetPlayerState();

    private static WithTemporaryCulture MineCulture() =>
        new(CultureInfo.GetCultureInfo("en"));

    private string Tr(string key, params object[] args)
    {
        using var culture = MineCulture();
        return args.Length == 0 ? Localizer[key].Value : Localizer[key, args].Value;
    }

    private bool CanUse(CCSPlayerController player, CommandInfo command)
    {
        if (!Config.Enabled || _roundEnded)
            return false;
        if (!_precacheRequested)
        {
            command.ReplyToCommand(Tr("chat.model"));
            return false;
        }
        if (player.TeamNum is not (2 or 3) || (Config.PlantTeam != 0 && player.TeamNum != Config.PlantTeam))
        {
            command.ReplyToCommand(Tr("chat.team"));
            return false;
        }
        return true;
    }

    private int Carried(int slot) => _inventory.GetValueOrDefault(slot);

    private void Buy(CCSPlayerController? player, CommandInfo command)
    {
        if (player is not { IsValid: true, PawnIsAlive: true, PlayerPawn.Value: { IsValid: true } pawn } ||
            !CanUse(player, command))
            return;
        if (Config.BuyZoneOnly && !pawn.InBuyZone)
        {
            command.ReplyToCommand(Tr("chat.buy_zone"));
            return;
        }
        int carried = Carried(player.Slot);
        if (carried >= Config.MaxCarry)
        {
            command.ReplyToCommand(Tr("chat.inventory_full", carried, Config.MaxCarry));
            return;
        }
        if (Config.PurchasePrice > 0)
        {
            var money = player.InGameMoneyServices;
            if (money == null || money.Account < Config.PurchasePrice)
            {
                command.ReplyToCommand(Tr("chat.need_money", Config.PurchasePrice));
                return;
            }
            money.Account -= Config.PurchasePrice;
            Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
        }

        _inventory[player.Slot] = carried + 1;
        command.ReplyToCommand(Tr("chat.purchased", Config.PurchasePrice, carried + 1, Config.MaxCarry));
    }

    private bool AtPlacementLimit(int slot) =>
        _mines.Count >= Config.MaxMinesOnMap ||
        _mines.Count(mine => mine.OwnerSlot == slot) >= Config.MaxMinesPerPlayer;

    private void Plant(CCSPlayerController? player, CommandInfo command)
    {
        if (player is not { IsValid: true, PawnIsAlive: true, PlayerPawn.Value: { IsValid: true } pawn } ||
            !CanUse(player, command))
            return;
        if (_pending.ContainsKey(player.Slot))
        {
            command.ReplyToCommand(Tr("chat.already_planting"));
            return;
        }
        if (Carried(player.Slot) == 0)
        {
            command.ReplyToCommand(Tr("chat.buy_first"));
            return;
        }
        if (AtPlacementLimit(player.Slot))
        {
            command.ReplyToCommand(Tr("chat.limit"));
            return;
        }
        if (!TryAimAtSurface(pawn, out var hit, out var normal))
        {
            command.ReplyToCommand(Tr("chat.aim"));
            return;
        }
        if (Occupied(hit + normal * Config.WallOffset))
        {
            command.ReplyToCommand(Tr("chat.occupied"));
            return;
        }

        V3(pawn.AbsOrigin!, out var origin);
        var request = new PendingPlant(hit, normal, origin, pawn.EyeAngles.Y, Server.CurrentTime + Config.PlantSeconds);
        if (Config.PlantSeconds == 0)
        {
            FinishPlant(player, request);
            return;
        }
        _pending.Add(player.Slot, request);
        player.PrintToCenter(Tr("center.planting", Config.PlantSeconds));
    }

    private bool TryAimAtSurface(CCSPlayerPawn pawn, out Vector3 hit, out Vector3 normal)
    {
        var eye = EyePosition(pawn);
        var surfaceTrace = TraceWorld(eye, eye + Forward(pawn.EyeAngles) * Config.PlantDistance, pawn);
        V3(surfaceTrace.EndPos, out hit);
        V3(surfaceTrace.Normal, out var surfaceNormal);
        if (!LaserGeometry.TryMountNormal(surfaceNormal, out normal) ||
            !surfaceTrace.DidHit() || surfaceTrace.IsAllSolid)
            return false;
        var surface = surfaceTrace.HitEntity();
        if (surface is { IsValid: true } && surface.Index != 0 && surface.DesignerName != "worldspawn")
            return false;

        return true;
    }

    private bool Occupied(Vector3 position) =>
        _mines.Any(mine => Vector3.DistanceSquared(mine.Position, position) < 18 * 18);

    private void AdvancePlanting()
    {
        foreach (var (slot, request) in _pending.ToArray())
        {
            var player = Utilities.GetPlayerFromSlot(slot);
            if (player is not { IsValid: true, PawnIsAlive: true, PlayerPawn.Value: { IsValid: true } pawn })
            {
                _pending.Remove(slot);
                continue;
            }
            V3(pawn.AbsOrigin!, out var origin);
            if (!Config.Enabled || _roundEnded ||
                Vector3.DistanceSquared(origin, request.PlayerOrigin) > Config.PlantMoveTolerance * Config.PlantMoveTolerance)
            {
                _pending.Remove(slot);
                player.PrintToCenter(Tr("center.canceled"));
                continue;
            }
            if (Server.CurrentTime < request.ReadyAt)
                continue;
            _pending.Remove(slot);
            if (!TryAimAtSurface(pawn, out var hit, out var normal) ||
                Vector3.Dot(request.Normal, normal) < 0.98f ||
                Vector3.DistanceSquared(request.SurfaceHit, hit) > 24 * 24)
            {
                player.PrintToCenter(Tr("center.same_surface"));
                continue;
            }
            FinishPlant(player, request);
        }
    }

    private void FinishPlant(CCSPlayerController player, PendingPlant request)
    {
        var position = request.SurfaceHit + request.Normal * Config.WallOffset;
        int carried = Carried(player.Slot);
        if (carried == 0 || AtPlacementLimit(player.Slot) || Occupied(position))
        {
            player.PrintToCenter(Tr("center.limit"));
            return;
        }

        var mount = LaserGeometry.MountAngles(request.Normal, request.ViewYaw);
        var angles = new QAngle(
            mount.X + Config.ModelPitchOffset,
            mount.Y + Config.ModelYawOffset,
            mount.Z + Config.ModelRollOffset);
        var (start, direction) = LaserGeometry.MountedBeam(position, request.Normal, angles.X, angles.Y, angles.Z,
            new Vector3(Config.LaserOffsetSide, Config.LaserOffsetUp, Config.LaserOffsetForward),
            Config.LaserEmitterClearance);
        var probeEnd = start + direction * WorldRayLength;
        bool floor = LaserGeometry.IsFloor(request.Normal);
        var beamTrace = TraceBeam(start, probeEnd, floor);
        V3(beamTrace.EndPos, out var end);
        if (floor && !beamTrace.DidHit())
            end = probeEnd;
        else
            end = LaserGeometry.ProjectBeamEnd(start, probeEnd, end);
        if ((!floor && !beamTrace.DidHit()) || beamTrace.IsAllSolid ||
            Vector3.DistanceSquared(start, end) < MinBeamLength * MinBeamLength)
        {
            player.PrintToCenter(Tr("center.no_beam_room"));
            return;
        }

        CDynamicProp? prop = null;
        try
        {
            prop = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic_override");
            if (prop is not { IsValid: true })
                throw new InvalidOperationException("Failed to create prop_dynamic_override.");
            using var keys = new CEntityKeyValues();
            keys.SetString("model", Config.ModelPath);
            keys.SetInt("solid", (int)SolidType_t.SOLID_VPHYSICS);
            keys.SetInt("health", Config.MineHealth);
            keys.SetBool("DisableBoneFollowers", true);
            prop.DispatchSpawn(keys);
            prop.AcceptInput("DisableCollision");
            prop.TakesDamage = false;
            prop.Health = Config.MineHealth;
            prop.MaxHealth = Config.MineHealth;
            prop.Teleport(Css(position), angles, new Vector(0, 0, 0));
            _mines.Add(new Mine(player.Slot, player.TeamNum, position, start, probeEnd, end, floor,
                Server.CurrentTime + Config.ArmSeconds, prop, Config.MineHealth));
            _inventory[player.Slot] = carried - 1;
            PlaySound(prop, Config.PlantSound);
            player.PrintToCenter(Config.ArmSeconds > 0
                ? Tr("center.arming", Config.ArmSeconds)
                : Tr("center.planted"));
        }
        catch (Exception exception)
        {
            Remove(prop);
            Logger.LogError(exception, "Failed to place the mine.");
            player.PrintToCenter(Tr("center.failed"));
        }
    }

    private void PickUp(CCSPlayerController? player, CommandInfo command)
    {
        if (player is not { IsValid: true, PawnIsAlive: true, PlayerPawn.Value: { IsValid: true } pawn })
            return;
        if (_pending.Remove(player.Slot))
        {
            command.ReplyToCommand(Tr("chat.canceled"));
            return;
        }
        var mine = FindNearbyMine(player, pawn, Config.PickupDistance, ownerOnly: true);
        if (mine is null)
        {
            command.ReplyToCommand(Tr("chat.none_nearby"));
            return;
        }
        RecoverMine(player, pawn, mine, command.ReplyToCommand);
    }

    private void OnUsePressed(CCSPlayerController player, PlayerButtons pressed, PlayerButtons released)
    {
        if ((pressed & PlayerButtons.Use) == 0 || _mines.Count == 0 ||
            player is not { IsValid: true, PawnIsAlive: true, PlayerPawn.Value: { IsValid: true } pawn })
            return;
        var mine = FindNearbyMine(player, pawn, Config.PickupDistance, ownerOnly: true, aimed: true);
        if (mine is not null)
            RecoverMine(player, pawn, mine, player.PrintToChat);
    }

    private Mine? FindNearbyMine(CCSPlayerController player, CCSPlayerPawn pawn, float distance,
        bool ownerOnly = false, bool aimed = false)
    {
        var eye = EyePosition(pawn);
        Trace.GetEntityWorldSpaceAABB(pawn, out var hullMins, out var hullMaxs);
        V3(hullMins, out var min);
        V3(hullMaxs, out var max);
        if (max.Z <= min.Z)
            min = max = eye;
        var center = (min + max) * 0.5f;
        var aim = aimed ? Forward(pawn.EyeAngles) : Vector3.Zero;
        Mine? nearest = null;
        float maxDistanceSquared = distance * distance;
        foreach (var mine in _mines)
        {
            if (!mine.Prop.IsValid || mine.RemainingHealth <= 0 || (ownerOnly && mine.OwnerSlot != player.Slot))
                continue;
            var distanceSquared = LaserGeometry.DistanceSquaredToHull(mine.Position, min, max);
            var toMine = mine.Position - eye;
            if (distanceSquared > maxDistanceSquared ||
                (aimed && Vector3.Dot(aim, toMine) < 0.55f * toMine.Length()) ||
                (!CanReachMine(center, mine) && !CanReachMine(eye, mine)))
                continue;
            nearest = mine;
            maxDistanceSquared = distanceSquared;
        }
        return nearest;
    }

    private void RecoverMine(CCSPlayerController player, CCSPlayerPawn pawn, Mine mine, Action<string> reply)
    {
        int index = _mines.IndexOf(mine);
        if (index < 0 || mine.RemainingHealth <= 0)
            return;
        RemoveMine(index);
        PlaySound(pawn, Config.PickupSound);
        int carried = Carried(player.Slot);
        if (carried >= Config.MaxCarry)
        {
            reply(Tr("chat.removed_full"));
            return;
        }
        _inventory[player.Slot] = carried + 1;
        reply(Tr("chat.recovered", carried + 1, Config.MaxCarry));
    }

    private static bool CanReachMine(Vector3 from, Mine mine)
    {
        if (Vector3.DistanceSquared(from, mine.Start) < 0.01f)
            return true;
        var reach = TraceWorld(from, mine.Start, mine.Prop);
        return !reach.IsAllSolid && (!reach.DidHit() || reach.Fraction >= 0.98f);
    }

    private HookResult OnMineDamage(CBaseEntity entity, CTakeDamageInfo info)
    {
        if (_mines.Count == 0)
            return HookResult.Continue;
        var mine = _mines.Find(candidate => candidate.Prop.Handle == entity.Handle);
        if (mine is null)
            return HookResult.Continue;
        if (mine.CollisionEnabled && mine.RemainingHealth > 0 &&
            (info.BitsDamageType & (DamageTypes_t.DMG_BULLET | DamageTypes_t.DMG_BUCKSHOT |
                DamageTypes_t.DMG_SLASH)) != 0 &&
            float.IsFinite(info.Damage) && info.Damage > 0)
        {
            mine.RemainingHealth = MathF.Max(0, mine.RemainingHealth - info.Damage);
            mine.Prop.Health = Math.Max(1, (int)MathF.Ceiling(mine.RemainingHealth));
            // The next tick removes the model and beam after the damage event.
        }
        return HookResult.Stop;
    }

    private void ShowNearbyMine(CCSPlayerController player, CCSPlayerPawn pawn)
    {
        var mine = FindNearbyMine(player, pawn, Config.HudDistance);
        if (mine is null)
            return;

        int health = (int)MathF.Ceiling(mine.RemainingHealth);
        int bars = Math.Clamp((int)MathF.Ceiling(mine.RemainingHealth * 10 / mine.MaxHealth), 0, 10);
        string color = bars > 5 ? "#A4EF80" : bars > 2 ? "#FFD275" : "#FF6464";
        float remaining = mine.ArmedAt - Server.CurrentTime;
        using var culture = MineCulture();
        string status = remaining > 0 ? Localizer["hud.arming", MathF.Ceiling(remaining)] : Localizer["hud.armed"];

        string prompt = mine.CollisionEnabled
            ? $"<font color='#B9C0C8'>{Localizer["hud.destroy"].Value}</font>"
            : "";
        if (mine.OwnerSlot == player.Slot)
        {
            var reachable = FindNearbyMine(player, pawn, Config.PickupDistance, ownerOnly: true, aimed: true);
            prompt = ReferenceEquals(mine, reachable)
                ? $"<font color='#F4CB72'>{Localizer["hud.pickup"].Value}</font>"
                : $"<font color='#B9C0C8'>{Localizer["hud.aim_pickup"].Value}</font>";
        }
        player.PrintToCenterHtml(
            $"<font color='#FF6868'><b>{Localizer["hud.title"].Value}</b></font><br><font color='#FFFFFF'>{status}</font><br>" +
            $"<font color='{color}'>[{new string('|', bars)}<font color='#5F6872'>{new string('|', 10 - bars)}</font>]</font> " +
            $"<font color='#FFFFFF'><b>{health} / {mine.MaxHealth} HP</b></font><br>{prompt}", 1);
    }

    private void CheckMines()
    {
        if (Server.TickCount % 2 != 0 || (_mines.Count == 0 && _pending.Count == 0))
            return;
        if (_pending.Count > 0)
            AdvancePlanting();
        if (_mines.Count == 0)
            return;
        var targets = new List<Target>();
        foreach (var controller in Utilities.GetPlayers())
        {
            if (!controller.PawnIsAlive || controller.TeamNum is not (2 or 3) ||
                controller.PlayerPawn.Value is not { IsValid: true } pawn)
                continue;
            Trace.GetEntityWorldSpaceAABB(pawn, out var mins, out var maxs);
            V3(mins, out var min);
            V3(maxs, out var max);
            if (max.Z > min.Z)
                targets.Add(new Target(pawn, controller.TeamNum, min, max));
            if (Config.HudDistance > 0 && Server.TickCount % 16 == 0 && !controller.IsBot)
                ShowNearbyMine(controller, pawn);
        }

        for (int i = _mines.Count - 1; i >= 0; i--)
        {
            var mine = _mines[i];
            if (!Config.Enabled || !mine.Prop.IsValid || mine.RemainingHealth <= 0)
            {
                RemoveMine(i);
                continue;
            }
            if (Server.CurrentTime < mine.ArmedAt)
                continue;
            if (!mine.CollisionEnabled)
            {
                var bodyCenter = (mine.Position + mine.Start) * 0.5f;
                if (!targets.Any(target => LaserGeometry.DistanceSquaredToHull(bodyCenter, target.Min, target.Max) < 81f))
                {
                    mine.Prop.AcceptInput("EnableCollision");
                    mine.Prop.TakesDamage = true;
                    mine.CollisionEnabled = true;
                }
            }
            if (mine.Beam is not { IsValid: true })
            {
                try
                {
                    mine.Beam = SpawnBeam(mine.Start, mine.InitialEnd);
                    if (!mine.ArmSoundPlayed)
                    {
                        mine.ArmSoundPlayed = true;
                        PlaySound(mine.Prop, Config.ArmSound);
                    }
                }
                catch (Exception exception)
                {
                    Logger.LogError(exception, "Failed to create the laser beam.");
                    RemoveMine(i);
                    continue;
                }
            }

            // Doors can close after placement. Use the current obstruction for detection.
            var beamTrace = TraceBeam(mine.Start, mine.ProbeEnd, mine.OnFloor, mine.Prop);
            V3(beamTrace.EndPos, out var end);
            if (beamTrace.IsAllSolid)
                end = mine.Start;
            else if (!beamTrace.DidHit())
                end = mine.OnFloor ? mine.ProbeEnd : mine.Start;
            else
                end = LaserGeometry.ProjectBeamEnd(mine.Start, mine.ProbeEnd, end);
            if (Vector3.DistanceSquared(mine.VisibleEnd, end) > 0.01f)
            {
                SetBeamEnd(mine.Beam!, end);
                mine.VisibleEnd = end;
            }
            if (!beamTrace.IsAllSolid && Vector3.DistanceSquared(mine.Start, end) > 0.5f &&
                targets.Any(target => target.Team != mine.Team && target.Pawn.IsValid && target.Pawn.Health > 0 &&
                    LaserGeometry.Intersects(mine.Start, end, target.Min - Vector3.One, target.Max + Vector3.One)))
            {
                RemoveMine(i);
                Detonate(mine, targets);
                // Killing the final enemy can synchronously fire round_end and clear the list.
                return;
            }
        }
    }

    private CBeam SpawnBeam(Vector3 start, Vector3 end)
    {
        var beam = Utilities.CreateEntityByName<CBeam>("beam");
        if (beam is not { IsValid: true })
            throw new InvalidOperationException("Entidad beam no disponible.");
        try
        {
            beam.BeamType = BeamType_t.BEAM_POINTS;
            beam.NumBeamEnts = 2;
            beam.TurnedOff = false;
            beam.Render = _beamColor;
            beam.Width = Config.BeamWidth;
            beam.EndWidth = Config.BeamWidth;
            beam.Teleport(Css(start), new QAngle(0, 0, 0), new Vector(0, 0, 0));
            WriteBeamEnd(beam, end);
            beam.DispatchSpawn();
            beam.BeamType = BeamType_t.BEAM_POINTS;
            beam.NumBeamEnts = 2;
            beam.TurnedOff = false;
            beam.Render = _beamColor;
            beam.Width = Config.BeamWidth;
            beam.EndWidth = Config.BeamWidth;
            SetBeamEnd(beam, end);
            Utilities.SetStateChanged(beam, "CBeam", "m_fWidth");
            Utilities.SetStateChanged(beam, "CBeam", "m_fEndWidth");
            Utilities.SetStateChanged(beam, "CBeam", "m_nBeamType");
            Utilities.SetStateChanged(beam, "CBeam", "m_nNumBeamEnts");
            return beam;
        }
        catch
        {
            Remove(beam);
            throw;
        }
    }

    private static void SetBeamEnd(CBeam beam, Vector3 end)
    {
        WriteBeamEnd(beam, end);
        Utilities.SetStateChanged(beam, "CBeam", "m_vecEndPos");
    }

    private static void WriteBeamEnd(CBeam beam, Vector3 end)
    {
        beam.EndPos.X = end.X;
        beam.EndPos.Y = end.Y;
        beam.EndPos.Z = end.Z;
    }

    private void Detonate(Mine mine, List<Target> targets)
    {
        CBaseEntity? effect = null;
        try
        {
            effect = Utilities.CreateEntityByName<CBaseEntity>("env_explosion");
            if (effect is { IsValid: true })
            {
                using var keys = new CEntityKeyValues();
                keys.SetInt("spawnflags", VisualOnlyExplosionFlags);
                keys.SetInt("iMagnitude", 100);
                effect.DispatchSpawn(keys);
                effect.Teleport(Css(mine.Start), new QAngle(0, 0, 0), new Vector(0, 0, 0));
                PlaySound(effect, Config.ExplosionSound);
                effect.AcceptInput("Explode");
                effect.AddEntityIOEvent("Kill", null, null, "", 2f);
            }
        }
        catch (Exception exception)
        {
            Remove(effect);
            Logger.LogError(exception, "Failed to display the explosion effect.");
        }

        foreach (var target in targets)
        {
            if (target.Team == mine.Team || !target.Pawn.IsValid || target.Pawn.Health <= 0)
                continue;
            var closest = Vector3.Clamp(mine.Start, target.Min, target.Max);
            var distance = Vector3.Distance(mine.Start, closest);
            if (distance >= Config.BlastRadius)
                continue;
            var center = (target.Min + target.Max) * 0.5f;
            if (TraceWorld(mine.Start, center, target.Pawn).DidHit())
                continue;
            int damage = (int)MathF.Round(Config.BlastDamage * (1 - distance / Config.BlastRadius));
            if (damage <= 0)
                continue;
            if (damage >= target.Pawn.Health)
                target.Pawn.CommitSuicide(false, true);
            else
            {
                target.Pawn.Health -= damage;
                Utilities.SetStateChanged(target.Pawn, "CBaseEntity", "m_iHealth");
            }
        }
    }

    private void PlaySound(CBaseEntity emitter, string? soundEvent)
    {
        if (string.IsNullOrWhiteSpace(soundEvent) || !emitter.IsValid)
            return;
        try
        {
            emitter.EmitSound(soundEvent.Trim());
        }
        catch (Exception exception)
        {
            Logger.LogWarning(exception, "Failed to play sound event {SoundEvent}.", soundEvent);
        }
    }

    private void ClearMines(int? ownerSlot = null)
    {
        for (int i = _mines.Count - 1; i >= 0; i--)
            if (ownerSlot is null || _mines[i].OwnerSlot == ownerSlot)
                RemoveMine(i);
    }

    private void ResetPlayerState(int? slot = null)
    {
        ClearMines(slot);
        if (slot is { } playerSlot)
        {
            _inventory.Remove(playerSlot);
            _pending.Remove(playerSlot);
        }
        else
        {
            _inventory.Clear();
            _pending.Clear();
        }
    }

    private void RemoveMine(int index)
    {
        var mine = _mines[index];
        _mines.RemoveAt(index);
        Remove(mine.Beam);
        Remove(mine.Prop);
    }

    private static void Remove(CEntityInstance? entity)
    {
        if (entity is { IsValid: true })
            entity.Remove();
    }

    private static Vector3 EyePosition(CCSPlayerPawn pawn)
    {
        V3(pawn.AbsOrigin!, out var origin);
        var offset = pawn.ViewOffset;
        return origin + new Vector3(offset.X, offset.Y, offset.Z);
    }

    private static Vector3 Forward(QAngle angles)
    {
        float pitch = angles.X * MathF.PI / 180;
        float yaw = angles.Y * MathF.PI / 180;
        return new Vector3(MathF.Cos(pitch) * MathF.Cos(yaw), MathF.Cos(pitch) * MathF.Sin(yaw), -MathF.Sin(pitch));
    }

    private static Vector Css(Vector3 value) => new(value.X, value.Y, value.Z);
    private static void V3(Vector value, out Vector3 result) => result = new(value.X, value.Y, value.Z);
    private static TraceResult TraceWorld(Vector3 start, Vector3 end, CBaseEntity? ignore = null) =>
        Trace.TraceEndShape(Css(start), Css(end), ignore, WorldTrace);

    private static TraceResult TraceBeam(Vector3 start, Vector3 end, bool floor, CBaseEntity? ignore = null) =>
        Trace.TraceEndShape(Css(start), Css(end), ignore, floor ? SkyTrace : WorldTrace);

    private static Color ParseColor(string? text) =>
        int.TryParse(text?.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb)
            ? Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255)
            : Color.FromArgb(255, 255, 52, 52);

    private readonly record struct PendingPlant(Vector3 SurfaceHit, Vector3 Normal, Vector3 PlayerOrigin,
        float ViewYaw, float ReadyAt);

    private sealed record Mine(int OwnerSlot, int Team, Vector3 Position, Vector3 Start, Vector3 ProbeEnd, Vector3 InitialEnd,
        bool OnFloor, float ArmedAt, CDynamicProp Prop, int MaxHealth)
    {
        public float RemainingHealth { get; set; } = MaxHealth;
        public bool CollisionEnabled { get; set; }
        public CBeam? Beam { get; set; }
        public bool ArmSoundPlayed { get; set; }
        public Vector3 VisibleEnd { get; set; } = InitialEnd;
    }

    private readonly record struct Target(CCSPlayerPawn Pawn, int Team, Vector3 Min, Vector3 Max);
}
