using CounterStrikeSharp.API.Core;

namespace OtakkuLaserMine;

public sealed class LaserMineConfig : BasePluginConfig
{
    internal const string DefaultModelPath = "models/otakku/lasermine/lm_hw20/lm_hw20_blue.vmdl";
    public bool Enabled { get; set; } = true;
    public string ModelPath { get; set; } = DefaultModelPath;
    public int PurchasePrice { get; set; } = 1500;
    public bool BuyZoneOnly { get; set; }
    public int MaxCarry { get; set; } = 2;
    // 3 = CT (humans), 2 = T, 0 = both teams.
    public int PlantTeam { get; set; } = 3;
    public int MaxMinesPerPlayer { get; set; } = 2;
    public int MaxMinesOnMap { get; set; } = 24;
    public float PlantDistance { get; set; } = 100;
    public float PlantSeconds { get; set; } = 1.5f;
    public float PlantMoveTolerance { get; set; } = 24;
    public float BeamWidth { get; set; } = 0.30f;
    public string BeamColor { get; set; } = "#3399FF";
    public float ArmSeconds { get; set; } = 3;
    public float PickupDistance { get; set; } = 72;
    public int MineHealth { get; set; } = 100;
    public float HudDistance { get; set; } = 96;
    public float BlastRadius { get; set; } = 375;
    public int BlastDamage { get; set; } = 250;
    public float WallOffset { get; set; } = 3.75f;
    public float LaserOffsetForward { get; set; } = 4.266398f;
    public float LaserOffsetUp { get; set; } = 0.87077f;
    public float LaserOffsetSide { get; set; } = -0.00463f;
    public float LaserEmitterClearance { get; set; } = 0.15f;
    public float ModelPitchOffset { get; set; }
    public float ModelYawOffset { get; set; }
    public float ModelRollOffset { get; set; }
    public string PlantSound { get; set; } = "c4.plant";
    public string ArmSound { get; set; } = "C4.LightFlash";
    public string PickupSound { get; set; } = "c4.disarmfinish";
    public string ExplosionSound { get; set; } = "BaseGrenade.Explode";
}
