#nullable enable
using UnityEngine;

namespace DotCraft.UnitySdk.Samples.TowerDefense;

public sealed class TowerDefenseAssets : ScriptableObject
{
    public Material? KenneyMaterial;
    public Shader? EffectsShader;

    public GameObject? TileGrass;
    public GameObject? TileCrystal;
    public GameObject? TileTree;
    public GameObject? TileTreeDouble;
    public GameObject? TileTreeQuad;
    public GameObject? TileRock;
    public GameObject? DetailCrystalLarge;
    public GameObject? SelectionPad;

    public GameObject? TowerBaseRound;
    public GameObject? TowerBaseSquare;
    public GameObject? TowerBaseHeavy;
    public GameObject? TowerCrystalTop;
    public GameObject? WeaponBallista;
    public GameObject? WeaponCannon;
    public GameObject? WeaponTurret;

    public GameObject? AmmoArrow;
    public GameObject? AmmoCannonball;
    public GameObject? AmmoBullet;

    public GameObject? EnemyScout;
    public GameObject? EnemyRaider;
    public GameObject? EnemyJuggernaut;
    public GameObject? EnemyBoss;
}
