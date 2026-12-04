#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DotCraft.UnitySdk.Samples.TowerDefense;

public enum TowerType
{
    Arrow,
    Cannon,
    Frost,
    Laser,
}

public enum TargetingMode
{
    First,
    Strongest,
    Closest,
}

public enum EnemyKind
{
    Scout,
    Raider,
    Juggernaut,
    Boss,
}

public enum MatchStatus
{
    Playing,
    Victory,
    Defeat,
}

public sealed record PadInfo(
    string PadId,
    int X,
    int Z,
    int RoadCoverage,
    string Zone,
    string? TowerType,
    int Level,
    string? Targeting,
    int UpgradeCost);

public sealed record TacticalOverview(
    int Wave,
    int TotalWaves,
    string WaveState,
    string NextWavePreview,
    int BaseHp,
    int MaxBaseHp,
    int Gold,
    int ActiveEnemyCount,
    string ActiveEnemySummary,
    int OrbitalCooldownSec,
    bool OrbitalReady,
    IReadOnlyList<PadInfo> Pads);

public sealed record ToolActionResult(bool Accepted, string Message, int GoldRemaining);

public sealed class TowerDefenseGame : MonoBehaviour
{
    public const int GridWidth = 11;
    public const int GridHeight = 7;
    public const int MaxBaseHp = 20;
    public const int StartingGold = 210;
    public const float OrbitalCooldownDuration = 22f;

    private static readonly Vector2Int[] PathCells =
    {
        new(1, 5), new(2, 5), new(3, 5), new(4, 5), new(5, 5),
        new(5, 4), new(5, 3), new(4, 3), new(3, 3), new(2, 3),
        new(2, 2), new(2, 1), new(3, 1), new(4, 1), new(5, 1),
        new(6, 1), new(7, 1), new(7, 2), new(7, 3), new(7, 4),
        new(7, 5), new(8, 5), new(9, 5), new(10, 5),
    };

    private static readonly (string Id, int X, int Z, string Zone)[] PadSpecs =
    {
        ("P1", 1, 4, "Entry"),
        ("P2", 2, 4, "Upper Bend"),
        ("P3", 4, 4, "Upper Killzone (U-Bend)"),
        ("P4", 1, 2, "West Flank"),
        ("P5", 6, 5, "North Bridge"),
        ("P6", 6, 4, "Center Choke"),
        ("P7", 6, 3, "Center Spine"),
        ("P8", 3, 2, "Lower Killzone (U-Bend)"),
        ("P9", 4, 2, "South Corridor"),
        ("P10", 8, 4, "Final Corridor"),
        ("P11", 9, 4, "Base Guard North"),
        ("P12", 9, 3, "Base Guard South"),
    };

    private sealed record WaveGroup(EnemyKind Kind, int Count, float Interval);
    private sealed record WaveSpec(string Title, string Hint, WaveGroup[] Groups);

    private static readonly WaveSpec[] Waves =
    {
        new("Scout Vanguard", "7 fast Scouts — light speedsters",
            new[] { new WaveGroup(EnemyKind.Scout, 7, 0.85f) }),
        new("Raider Column", "8 Raiders + 5 Scouts — steady pressure",
            new[] { new WaveGroup(EnemyKind.Raider, 8, 0.9f), new WaveGroup(EnemyKind.Scout, 5, 0.6f) }),
        new("Swarm Rush", "18 fast Scouts in tight clusters — Cannon AoE & Frost shine!",
            new[] { new WaveGroup(EnemyKind.Scout, 18, 0.42f) }),
        new("Armored Convoy", "6 Armored Juggernauts (40% armor) + 6 Raiders — Laser pierces armor!",
            new[] { new WaveGroup(EnemyKind.Juggernaut, 6, 1.35f), new WaveGroup(EnemyKind.Raider, 6, 0.7f) }),
        new("Combined Assault", "Mixed Juggernauts, Raiders & flanking Scouts",
            new[] { new WaveGroup(EnemyKind.Juggernaut, 5, 1.2f), new WaveGroup(EnemyKind.Scout, 12, 0.4f), new WaveGroup(EnemyKind.Raider, 8, 0.75f) }),
        new("Dreadnought Boss", "GIANT BOSS (1500 HP) + Juggernaut escorts!",
            new[] { new WaveGroup(EnemyKind.Raider, 6, 0.7f), new WaveGroup(EnemyKind.Boss, 1, 1.8f), new WaveGroup(EnemyKind.Juggernaut, 4, 1.2f) }),
    };

    [SerializeField] private TowerDefenseAssets? _assets;

    private readonly Dictionary<string, BuildPad> _pads = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<BuildPad> _padList = new();
    private readonly List<EnemyUnit> _enemies = new();
    private readonly List<ProjectileFx> _projectiles = new();
    private readonly Queue<(EnemyKind Kind, float Delay)> _spawnQueue = new();

    private Transform _worldRoot = null!;
    private Transform _dynamicRoot = null!;
    private Transform? _homeCrystal;
    private Camera? _mainCamera;
    private TowerDefenseCameraRig? _cameraRig;
    private TowerDefenseBattleFx _battleFx = null!;

    private float _prepTimer;
    private float _spawnTimer;
    private bool _waveSpawning;
    private float _orbitalCooldown;
    private float _simSpeed = 1f;
    private float _goldTriggerTimer;
    private int _lastAutoWaveTriggered;

    public int CurrentWave { get; private set; }
    public int TotalWaves => Waves.Length;
    public int BaseHp { get; private set; }
    public int Gold { get; private set; }
    public int Kills { get; private set; }
    public MatchStatus Status { get; private set; }
    public bool IsPreWave => !_waveSpawning && _enemies.Count == 0 && CurrentWave < Waves.Length && Status == MatchStatus.Playing;
    public float PrepTimeRemaining => Mathf.Max(0f, _prepTimer);
    public float SimSpeed => _simSpeed;
    public bool OrbitalReady => _orbitalCooldown <= 0.01f;
    public float OrbitalCooldown => Mathf.Max(0f, _orbitalCooldown);

    public event Action? OnStateChanged;
    public event Action<string>? OnAutoCommanderTrigger;
    internal event Action? OnMatchReset;

    private sealed class BuildPad
    {
        public string Id = string.Empty;
        public int X;
        public int Z;
        public string Zone = string.Empty;
        public int RoadCoverage;
        public Vector3 WorldPos;
        public GameObject? PadMarker;
        public TowerUnit? Tower;
    }

    private sealed class TowerUnit
    {
        public TowerType Type;
        public int Level = 1;
        public TargetingMode Targeting = TargetingMode.First;
        public int TotalInvested;
        public float FireCooldown;
        public float Recoil;
        public float PopAnim = 1f;
        public GameObject Root = null!;
        public Transform? TurretPivot;
    }

    private sealed class EnemyUnit
    {
        public EnemyKind Kind;
        public float Hp;
        public float MaxHp;
        public float BaseSpeed;
        public float Armor;
        public int Reward;
        public int BaseDamage;
        public float SlowTimer;
        public int WaypointIndex;
        public float PathProgress;
        public float HoverOffset;
        public GameObject Root = null!;
        public Transform Visual = null!;
        public Transform HpBarFill = null!;
    }

    private sealed class ProjectileFx
    {
        public GameObject Go = null!;
        public EnemyUnit? Target;
        public Vector3 LastTargetPos;
        public Vector3 StartPos;
        public float Progress;
        public float Duration;
        public float ArcHeight;
        public float Damage;
        public float SplashRadius;
        public bool ArmorPiercing;
    }

    private void Awake()
    {
        _mainCamera = Camera.main;
        if (_mainCamera != null)
        {
            _cameraRig = _mainCamera.GetComponent<TowerDefenseCameraRig>();
            if (_cameraRig == null)
                _cameraRig = _mainCamera.gameObject.AddComponent<TowerDefenseCameraRig>();
        }

        _worldRoot = new GameObject("MapRoot").transform;
        _worldRoot.SetParent(transform, false);
        _dynamicRoot = new GameObject("DynamicRoot").transform;
        _dynamicRoot.SetParent(transform, false);

        _battleFx = gameObject.AddComponent<TowerDefenseBattleFx>();
        _battleFx.Initialize(transform, _assets?.EffectsShader);
        BuildBoard();
        ResetMatch();
    }

    public void SetSimSpeed(float speed)
    {
        _simSpeed = Mathf.Clamp(speed, 1f, 3f);
        OnStateChanged?.Invoke();
    }

    public void ResetMatch()
    {
        _battleFx.Clear();
        foreach (Transform child in _dynamicRoot)
            Destroy(child.gameObject);

        _enemies.Clear();
        _projectiles.Clear();
        _spawnQueue.Clear();

        foreach (var pad in _padList)
        {
            pad.Tower = null;
            if (pad.PadMarker is not null)
                pad.PadMarker.SetActive(true);
        }

        CurrentWave = 0;
        BaseHp = MaxBaseHp;
        Gold = StartingGold;
        Kills = 0;
        Status = MatchStatus.Playing;
        _waveSpawning = false;
        _prepTimer = 4.0f;
        _orbitalCooldown = 0f;
        _goldTriggerTimer = 0f;
        _lastAutoWaveTriggered = 0;

        OnStateChanged?.Invoke();
        OnMatchReset?.Invoke();
        OnAutoCommanderTrigger?.Invoke("Wave 1 (Scout Vanguard) starts in 4 seconds! Inspect the board and build our opening defense on high-coverage pads.");
    }

    private void Update()
    {
        if (Status != MatchStatus.Playing)
        {
            UpdateVisualAmbient(Time.deltaTime);
            _battleFx.Tick(Time.deltaTime);
            return;
        }

        float dt = Time.deltaTime * _simSpeed;
        UpdateVisualAmbient(dt);

        if (_orbitalCooldown > 0f)
            _orbitalCooldown = Mathf.Max(0f, _orbitalCooldown - dt);

        UpdateWaves(dt);
        UpdateEnemies(dt);
        UpdateTowers(dt);
        UpdateProjectiles(dt);
        _battleFx.Tick(dt);
        if (_waveSpawning || _enemies.Count > 0)
        {
            _goldTriggerTimer += dt;
            if (_goldTriggerTimer >= 8.5f && Gold >= 95)
            {
                _goldTriggerTimer = 0f;
                OnAutoCommanderTrigger?.Invoke($"Mid-wave reinforcement check (Wave {CurrentWave}, {Gold}g available, {_enemies.Count} enemies active). Reinforce, upgrade, or cast orbital strike if helpful.");
            }
        }
    }

    private void UpdateVisualAmbient(float dt)
    {
        if (_homeCrystal is not null)
        {
            _homeCrystal.Rotate(0f, 36f * dt, 0f, Space.World);
            var p = _homeCrystal.localPosition;
            p.y = 0.25f + Mathf.Sin(Time.time * 2.2f) * 0.08f;
            _homeCrystal.localPosition = p;
        }
    }

    private void UpdateWaves(float dt)
    {
        if (_waveSpawning)
        {
            _spawnTimer -= dt;
            if (_spawnTimer <= 0f)
            {
                if (_spawnQueue.Count > 0)
                {
                    var next = _spawnQueue.Dequeue();
                    SpawnEnemy(next.Kind);
                    _spawnTimer = next.Delay;
                }
                else
                {
                    _waveSpawning = false;
                }
            }
            return;
        }

        if (_enemies.Count > 0)
            return;

        if (CurrentWave >= Waves.Length)
        {
            Status = MatchStatus.Victory;
            OnStateChanged?.Invoke();
            return;
        }

        if (_lastAutoWaveTriggered < CurrentWave + 1 && CurrentWave > 0)
        {
            _lastAutoWaveTriggered = CurrentWave + 1;
            _prepTimer = 4.5f;
            Gold += 45 + CurrentWave * 10;
            OnStateChanged?.Invoke();
            var nextSpec = Waves[CurrentWave];
            OnAutoCommanderTrigger?.Invoke($"Wave {CurrentWave} cleared! Next is Wave {CurrentWave + 1}: {nextSpec.Title} ({nextSpec.Hint}). Spend our {Gold}g wisely to counter it!");
        }

        _prepTimer -= dt;
        if (_prepTimer <= 0f)
            StartNextWave();
    }

    private void StartNextWave()
    {
        if (CurrentWave >= Waves.Length) return;
        var spec = Waves[CurrentWave];
        CurrentWave++;
        _lastAutoWaveTriggered = CurrentWave;
        _spawnQueue.Clear();
        foreach (var group in spec.Groups)
        {
            for (int i = 0; i < group.Count; i++)
                _spawnQueue.Enqueue((group.Kind, group.Interval));
        }

        _waveSpawning = true;
        _spawnTimer = 0.15f;
        _goldTriggerTimer = 0f;
        OnStateChanged?.Invoke();
    }

    private void SpawnEnemy(EnemyKind kind)
    {
        GameObject? prefab = kind switch
        {
            EnemyKind.Scout => _assets?.EnemyScout,
            EnemyKind.Raider => _assets?.EnemyRaider,
            EnemyKind.Juggernaut => _assets?.EnemyJuggernaut,
            _ => _assets?.EnemyBoss,
        };

        var root = new GameObject($"Enemy_{kind}");
        root.transform.SetParent(_dynamicRoot, false);
        root.transform.position = CellToWorld(PathCells[0]) + new Vector3(0f, 0.52f, 0f);

        GameObject visualGo = prefab is not null
            ? Instantiate(prefab, root.transform)
            : GameObject.CreatePrimitive(PrimitiveType.Sphere);
        visualGo.transform.SetParent(root.transform, false);
        visualGo.transform.localPosition = Vector3.zero;
        ApplyKenneyMaterial(visualGo);

        float scale = kind switch
        {
            EnemyKind.Scout => 0.62f,
            EnemyKind.Raider => 0.76f,
            EnemyKind.Juggernaut => 0.96f,
            _ => 1.38f,
        };
        visualGo.transform.localScale = Vector3.one * scale;
        var barBg = GameObject.CreatePrimitive(PrimitiveType.Quad);
        Destroy(barBg.GetComponent<Collider>());
        barBg.transform.SetParent(root.transform, false);
        barBg.transform.localPosition = new Vector3(0f, 0.62f * scale + 0.25f, 0f);
        barBg.transform.localScale = new Vector3(kind == EnemyKind.Boss ? 1.15f : 0.72f, 0.11f, 1f);
        SetUnlitColor(barBg, new Color(0.08f, 0.1f, 0.15f, 0.9f));

        var barFill = GameObject.CreatePrimitive(PrimitiveType.Quad);
        Destroy(barFill.GetComponent<Collider>());
        barFill.transform.SetParent(barBg.transform, false);
        barFill.transform.localPosition = new Vector3(0f, 0f, -0.01f);
        barFill.transform.localScale = new Vector3(0.96f, 0.78f, 1f);
        SetUnlitColor(barFill, kind == EnemyKind.Boss ? new Color(1f, 0.28f, 0.22f) : new Color(0.22f, 0.92f, 0.45f));

        float hp = kind switch
        {
            EnemyKind.Scout => 62f + CurrentWave * 8f,
            EnemyKind.Raider => 128f + CurrentWave * 16f,
            EnemyKind.Juggernaut => 310f + CurrentWave * 30f,
            _ => 1500f,
        };

        var unit = new EnemyUnit
        {
            Kind = kind,
            Hp = hp,
            MaxHp = hp,
            BaseSpeed = kind switch
            {
                EnemyKind.Scout => 2.55f,
                EnemyKind.Raider => 1.75f,
                EnemyKind.Juggernaut => 1.12f,
                _ => 0.85f,
            },
            Armor = kind switch
            {
                EnemyKind.Juggernaut => 0.40f,
                EnemyKind.Boss => 0.25f,
                _ => 0f,
            },
            Reward = kind switch
            {
                EnemyKind.Scout => 14,
                EnemyKind.Raider => 22,
                EnemyKind.Juggernaut => 42,
                _ => 200,
            },
            BaseDamage = kind == EnemyKind.Boss ? 8 : (kind == EnemyKind.Juggernaut ? 3 : 1),
            WaypointIndex = 1,
            HoverOffset = UnityEngine.Random.Range(0f, 6.28f),
            Root = root,
            Visual = visualGo.transform,
            HpBarFill = barFill.transform,
        };

        _enemies.Add(unit);
    }

    private void UpdateEnemies(float dt)
    {
        for (int i = _enemies.Count - 1; i >= 0; i--)
        {
            var e = _enemies[i];
            if (e.SlowTimer > 0f) e.SlowTimer = Mathf.Max(0f, e.SlowTimer - dt);

            float speed = e.BaseSpeed * (e.SlowTimer > 0f ? 0.55f : 1f);
            Vector3 target = CellToWorld(PathCells[e.WaypointIndex]) + new Vector3(0f, 0.52f, 0f);
            Vector3 pos = e.Root.transform.position;
            Vector3 toTarget = target - pos;
            float step = speed * dt;

            if (toTarget.magnitude <= step)
            {
                e.Root.transform.position = target;
                e.WaypointIndex++;
                e.PathProgress = e.WaypointIndex;
                if (e.WaypointIndex >= PathCells.Length)
                {
                    BaseHp = Mathf.Max(0, BaseHp - e.BaseDamage);
                    _cameraRig?.Shake(0.65f);
                    _battleFx.Pulse(target, 1.3f, 0.35f, new Color(1f, 0.32f, 0.25f, 0.62f));
                    Destroy(e.Root);
                    _enemies.RemoveAt(i);
                    if (BaseHp <= 0)
                    {
                        Status = MatchStatus.Defeat;
                    }
                    OnStateChanged?.Invoke();
                    continue;
                }
            }
            else
            {
                Vector3 dir = toTarget.normalized;
                e.Root.transform.position = pos + dir * step;
                e.PathProgress = (e.WaypointIndex - 1) + (1f - Mathf.Clamp01(toTarget.magnitude));
                e.Visual.Rotate(0f, (e.Kind == EnemyKind.Boss ? 48f : 110f) * dt, 0f, Space.Self);
            }

            float bob = Mathf.Sin(Time.time * 4.2f + e.HoverOffset) * 0.08f;
            e.Visual.localPosition = new Vector3(0f, bob, 0f);
            if (_mainCamera is not null && e.HpBarFill.parent is { } barBg)
            {
                barBg.rotation = _mainCamera.transform.rotation;
                float ratio = Mathf.Clamp01(e.Hp / e.MaxHp);
                e.HpBarFill.localScale = new Vector3(Mathf.Max(0.01f, ratio * 0.96f), 0.78f, 1f);
                e.HpBarFill.localPosition = new Vector3(-(1f - ratio) * 0.48f, 0f, -0.01f);
            }
        }
    }

    private void UpdateTowers(float dt)
    {
        foreach (var pad in _padList)
        {
            var tower = pad.Tower;
            if (tower is null) continue;

            if (tower.PopAnim > 0f)
            {
                tower.PopAnim = Mathf.Max(0f, tower.PopAnim - dt * 4.5f);
                float stretch = Mathf.Sin(tower.PopAnim * Mathf.PI) * 0.08f;
                tower.Root.transform.localScale = new Vector3(1f, 1f + (tower.Level - 1) * 0.14f + stretch, 1f);
            }

            if (tower.Recoil > 0f)
                tower.Recoil = Mathf.Max(0f, tower.Recoil - dt * 6f);

            tower.FireCooldown -= dt;

            var stats = GetTowerStats(tower.Type, tower.Level);
            var target = AcquireTarget(pad.WorldPos, stats.Range, tower.Targeting);

            if (target is not null && tower.TurretPivot is not null && tower.Type != TowerType.Frost)
            {
                Vector3 dir = target.Root.transform.position - tower.TurretPivot.position;
                dir.y = 0f;
                if (dir.sqrMagnitude > 0.001f)
                {
                    Quaternion desired = Quaternion.LookRotation(dir.normalized, Vector3.up);
                    tower.TurretPivot.rotation = Quaternion.Slerp(tower.TurretPivot.rotation, desired, dt * 14f);
                }

                float recoilOffset = Mathf.Sin(tower.Recoil * Mathf.PI) * -0.14f;
                tower.TurretPivot.localPosition = Vector3.up * TowerDefenseTowerVisual.SeatHeight
                    + tower.TurretPivot.localRotation * Vector3.forward * recoilOffset;
            }

            if (target is not null && tower.FireCooldown <= 0f)
            {
                tower.FireCooldown = stats.FireInterval;
                tower.Recoil = 1f;
                FireTower(pad, tower, target, stats);
            }
        }
    }

    private void FireTower(BuildPad pad, TowerUnit tower, EnemyUnit target, TowerStats stats)
    {
        Vector3 muzzle = TowerDefenseTowerVisual.Muzzle(pad.WorldPos, tower.TurretPivot, tower.Type);

        if (tower.Type == TowerType.Frost)
        {
            _battleFx.Pulse(pad.WorldPos, stats.Range * 2f, 0.42f, new Color(0.36f, 0.85f, 1f, 0.60f));
            for (int i = _enemies.Count - 1; i >= 0; i--)
            {
                var e = _enemies[i];
                if (Vector3.Distance(e.Root.transform.position, pad.WorldPos) <= stats.Range)
                {
                    e.SlowTimer = Mathf.Max(e.SlowTimer, 2.6f);
                    ApplyDamage(e, stats.Damage, armorPiercing: false);
                }
            }
            return;
        }

        GameObject? ammoPrefab = tower.Type switch
        {
            TowerType.Arrow => _assets?.AmmoArrow,
            TowerType.Cannon => _assets?.AmmoCannonball,
            _ => _assets?.AmmoBullet,
        };

        GameObject projGo = ammoPrefab is not null
            ? Instantiate(ammoPrefab, _dynamicRoot)
            : GameObject.CreatePrimitive(PrimitiveType.Sphere);

        projGo.transform.position = muzzle;
        projGo.transform.localScale = Vector3.one * (tower.Type == TowerType.Cannon ? 0.63f : 0.48f);
        if (projGo.TryGetComponent<Collider>(out var col)) Destroy(col);
        ApplyKenneyMaterial(projGo);
        _battleFx.ConfigureTrail(projGo, tower.Type);

        float dist = Vector3.Distance(pad.WorldPos + Vector3.up * 1.32f, target.Root.transform.position);
        float speed = tower.Type == TowerType.Cannon ? 6.5f : (tower.Type == TowerType.Laser ? 16f : 12.5f);

        _projectiles.Add(new ProjectileFx
        {
            Go = projGo,
            Target = target,
            LastTargetPos = target.Root.transform.position,
            StartPos = muzzle,
            Duration = Mathf.Max(0.08f, dist / speed),
            ArcHeight = tower.Type == TowerType.Cannon ? 1.45f : 0.18f,
            Damage = stats.Damage,
            SplashRadius = tower.Type == TowerType.Cannon ? 1.55f : 0f,
            ArmorPiercing = tower.Type == TowerType.Laser,
        });
    }

    private void UpdateProjectiles(float dt)
    {
        for (int i = _projectiles.Count - 1; i >= 0; i--)
        {
            var p = _projectiles[i];
            if (p.Target is not null && p.Target.Root != null && p.Target.Hp > 0f)
                p.LastTargetPos = p.Target.Root.transform.position;

            p.Progress += dt / p.Duration;
            float t = Mathf.Clamp01(p.Progress);
            Vector3 pos = Vector3.Lerp(p.StartPos, p.LastTargetPos, t);
            pos.y += Mathf.Sin(t * Mathf.PI) * p.ArcHeight;

            Vector3 prev = p.Go.transform.position;
            p.Go.transform.position = pos;
            Vector3 vel = pos - prev;
            if (vel.sqrMagnitude > 0.0001f)
                p.Go.transform.rotation = Quaternion.LookRotation(vel.normalized);

            if (p.Progress >= 1f)
            {
                if (p.SplashRadius > 0f)
                {
                    _battleFx.Burst(p.LastTargetPos, large: true, new Color(1f, 0.61f, 0.35f, 0.85f));
                    _battleFx.Pulse(p.LastTargetPos, p.SplashRadius * 2f, 0.28f, new Color(1f, 0.59f, 0.28f, 0.4f));
                    for (int eIdx = _enemies.Count - 1; eIdx >= 0; eIdx--)
                    {
                        var e = _enemies[eIdx];
                        if (Vector3.Distance(e.Root.transform.position, p.LastTargetPos) <= p.SplashRadius)
                            ApplyDamage(e, p.Damage, p.ArmorPiercing);
                    }
                }
                else if (p.Target is not null && p.Target.Root != null && p.Target.Hp > 0f)
                {
                    _battleFx.Burst(p.LastTargetPos, large: false,
                        p.ArmorPiercing ? new Color(0.43f, 0.88f, 1f, 0.68f) : new Color(1f, 0.79f, 0.53f, 0.7f));
                    ApplyDamage(p.Target, p.Damage, p.ArmorPiercing);
                }

                Destroy(p.Go);
                _projectiles.RemoveAt(i);
            }
        }
    }

    private void ApplyDamage(EnemyUnit enemy, float rawDamage, bool armorPiercing)
    {
        if (enemy.Hp <= 0f) return;
        float mult = armorPiercing ? 1f : (1f - enemy.Armor);
        enemy.Hp -= rawDamage * mult;

        if (enemy.Hp <= 0f)
        {
            Vector3 deathPos = enemy.Root.transform.position;
            bool boss = enemy.Kind == EnemyKind.Boss;
            _battleFx.Burst(deathPos, boss, new Color(0.86f, 0.72f, 0.52f, 0.62f));
            if (boss)
                _cameraRig?.Shake(1f);

            Gold += enemy.Reward;
            Kills++;
            Destroy(enemy.Root);
            _enemies.Remove(enemy);
            OnStateChanged?.Invoke();
        }
    }

    private EnemyUnit? AcquireTarget(Vector3 origin, float range, TargetingMode mode)
    {
        EnemyUnit? best = null;
        float bestScore = float.NegativeInfinity;

        foreach (var e in _enemies)
        {
            float dist = Vector3.Distance(origin, e.Root.transform.position);
            if (dist > range) continue;

            float score = mode switch
            {
                TargetingMode.Strongest => e.Hp * 10f + e.PathProgress,
                TargetingMode.Closest => -dist,
                _ => e.PathProgress,
            };

            if (score > bestScore)
            {
                bestScore = score;
                best = e;
            }
        }

        return best;
    }

    public TacticalOverview GetTacticalOverview()
    {
        string waveState = Status != MatchStatus.Playing
            ? Status.ToString()
            : (_waveSpawning || _enemies.Count > 0 ? "Active Combat" : $"Prep ({PrepTimeRemaining:F1}s until Wave {CurrentWave + 1})");

        string nextPreview = CurrentWave < Waves.Length
            ? $"Wave {CurrentWave + 1}: {Waves[CurrentWave].Title} — {Waves[CurrentWave].Hint}"
            : "Final wave active!";

        var enemyCounts = _enemies.GroupBy(e => e.Kind)
            .Select(g => $"{g.Count()}x {g.Key}")
            .ToArray();
        string enemySummary = enemyCounts.Length > 0 ? string.Join(", ", enemyCounts) : "None";

        var padInfos = _padList.Select(p => new PadInfo(
            p.Id,
            p.X,
            p.Z,
            p.RoadCoverage,
            p.Zone,
            p.Tower?.Type.ToString().ToLowerInvariant(),
            p.Tower?.Level ?? 0,
            p.Tower?.Targeting.ToString().ToLowerInvariant(),
            p.Tower is not null && p.Tower.Level < 3 ? GetUpgradeCost(p.Tower.Type, p.Tower.Level) : 0)).ToArray();

        return new TacticalOverview(
            Mathf.Max(1, CurrentWave),
            Waves.Length,
            waveState,
            nextPreview,
            BaseHp,
            MaxBaseHp,
            Gold,
            _enemies.Count,
            enemySummary,
            Mathf.CeilToInt(OrbitalCooldown),
            OrbitalReady,
            padInfos);
    }

    public ToolActionResult BuildTower(string padId, string towerTypeName)
    {
        if (Status != MatchStatus.Playing)
            return new ToolActionResult(false, "Match is already finished.", Gold);
        if (!_pads.TryGetValue(padId?.Trim() ?? string.Empty, out var pad))
            return new ToolActionResult(false, $"Unknown pad '{padId}'. Valid pads: P1..P12.", Gold);
        if (pad.Tower is not null)
            return new ToolActionResult(false, $"Pad {pad.Id} already has a Lv{pad.Tower.Level} {pad.Tower.Type} tower. Upgrade or sell it first.", Gold);
        if (!TryParseTowerType(towerTypeName, out var type))
            return new ToolActionResult(false, "Unknown tower type. Valid types: arrow (60g), frost (80g), cannon (95g), laser (120g).", Gold);

        int cost = GetBuildCost(type);
        if (Gold < cost)
            return new ToolActionResult(false, $"Not enough gold for {type} (needs {cost}g, have {Gold}g).", Gold);

        Gold -= cost;
        pad.Tower = CreateTowerVisual(pad, type, cost);
        if (pad.PadMarker is not null)
            pad.PadMarker.SetActive(false);

        _battleFx.Pulse(pad.WorldPos, 1.12f, 0.23f, new Color(0.55f, 0.83f, 0.86f, 0.40f));
        OnStateChanged?.Invoke();
        return new ToolActionResult(true, $"Built {type} tower on {pad.Id} ({pad.Zone}) for {cost}g.", Gold);
    }

    public ToolActionResult UpgradeTower(string padId)
    {
        if (Status != MatchStatus.Playing)
            return new ToolActionResult(false, "Match is already finished.", Gold);
        if (!_pads.TryGetValue(padId?.Trim() ?? string.Empty, out var pad) || pad.Tower is null)
            return new ToolActionResult(false, $"No tower on pad '{padId}' to upgrade.", Gold);
        if (pad.Tower.Level >= 3)
            return new ToolActionResult(false, $"Tower on {pad.Id} is already max level (Lv3).", Gold);

        int cost = GetUpgradeCost(pad.Tower.Type, pad.Tower.Level);
        if (Gold < cost)
            return new ToolActionResult(false, $"Not enough gold to upgrade {pad.Id} (needs {cost}g, have {Gold}g).", Gold);

        Gold -= cost;
        pad.Tower.Level++;
        pad.Tower.TotalInvested += cost;
        pad.Tower.PopAnim = 1f;
        _battleFx.Pulse(pad.WorldPos, 1.31f, 0.28f, new Color(0.64f, 0.80f, 1f, 0.51f));
        OnStateChanged?.Invoke();
        return new ToolActionResult(true, $"Upgraded {pad.Tower.Type} on {pad.Id} to Lv{pad.Tower.Level} for {cost}g.", Gold);
    }

    public ToolActionResult SellTower(string padId)
    {
        if (Status != MatchStatus.Playing)
            return new ToolActionResult(false, "Match is already finished.", Gold);
        if (!_pads.TryGetValue(padId?.Trim() ?? string.Empty, out var pad) || pad.Tower is null)
            return new ToolActionResult(false, $"No tower on pad '{padId}' to sell.", Gold);

        int refund = Mathf.RoundToInt(pad.Tower.TotalInvested * 0.7f);
        string oldName = $"Lv{pad.Tower.Level} {pad.Tower.Type}";
        Destroy(pad.Tower.Root);
        pad.Tower = null;
        if (pad.PadMarker is not null)
            pad.PadMarker.SetActive(true);

        Gold += refund;
        OnStateChanged?.Invoke();
        return new ToolActionResult(true, $"Sold {oldName} on {pad.Id} for +{refund}g.", Gold);
    }

    public ToolActionResult SetTowerTargeting(string padId, string modeName)
    {
        if (!_pads.TryGetValue(padId?.Trim() ?? string.Empty, out var pad) || pad.Tower is null)
            return new ToolActionResult(false, $"No tower on pad '{padId}'.", Gold);
        if (!Enum.TryParse<TargetingMode>(modeName?.Trim(), ignoreCase: true, out var mode))
            return new ToolActionResult(false, "Unknown targeting mode. Use: first, strongest, closest.", Gold);

        pad.Tower.Targeting = mode;
        OnStateChanged?.Invoke();
        return new ToolActionResult(true, $"Set {pad.Id} targeting to {mode}.", Gold);
    }

    public ToolActionResult CastOrbitalStrike(string reason)
    {
        if (Status != MatchStatus.Playing)
            return new ToolActionResult(false, "Match is already finished.", Gold);
        if (!OrbitalReady)
            return new ToolActionResult(false, $"Orbital Strike is on cooldown ({Mathf.CeilToInt(OrbitalCooldown)}s remaining).", Gold);
        if (_enemies.Count == 0)
            return new ToolActionResult(false, "No active enemies on the field to strike.", Gold);
        EnemyUnit bestCenter = _enemies[0];
        float bestScore = -1f;
        foreach (var candidate in _enemies)
        {
            float score = candidate.PathProgress * 2f + candidate.Hp * 0.02f;
            foreach (var other in _enemies)
            {
                if (Vector3.Distance(candidate.Root.transform.position, other.Root.transform.position) <= 2.4f)
                    score += 8f;
            }
            if (score > bestScore)
            {
                bestScore = score;
                bestCenter = candidate;
            }
        }

        Vector3 impactPos = bestCenter.Root.transform.position;
        _orbitalCooldown = OrbitalCooldownDuration;
        _cameraRig?.Shake(1f);

        _battleFx.StrikeBeam(impactPos, 0.46f, new Color(0.45f, 0.82f, 1f, 0.82f));
        _battleFx.Pulse(impactPos, 5.2f, 0.48f, new Color(0.36f, 0.91f, 1f, 0.55f));

        int hitCount = 0;
        for (int i = _enemies.Count - 1; i >= 0; i--)
        {
            var e = _enemies[i];
            if (Vector3.Distance(e.Root.transform.position, impactPos) <= 2.6f)
            {
                hitCount++;
                ApplyDamage(e, 240f, armorPiercing: true);
            }
        }

        OnStateChanged?.Invoke();
        return new ToolActionResult(true, $"Orbital Strike hit {hitCount} enemies for 240 armor-piercing damage!", Gold);
    }

    private void BuildBoard()
    {
        var pathSet = new HashSet<Vector2Int>(PathCells);
        var padMap = PadSpecs.ToDictionary(p => new Vector2Int(p.X, p.Z));

        for (int x = 0; x < GridWidth; x++)
        {
            for (int z = 0; z < GridHeight; z++)
            {
                var cell = new Vector2Int(x, z);
                Vector3 pos = CellToWorld(cell);

                if (pathSet.Contains(cell))
                {
                    InstantiateTile(_assets?.TileGrass, pos, 0f);
                }
                else if (padMap.TryGetValue(cell, out var spec))
                {
                    InstantiateTile(_assets?.TileGrass, pos, 0f);
                    var marker = InstantiateTile(_assets?.SelectionPad, pos + new Vector3(0f, 0.205f, 0f), 0f);
                    if (marker is not null)
                        marker.transform.localScale = new Vector3(0.86f, 1f, 0.86f);

                    int coverage = PathCells.Count(pc => Vector2.Distance(new Vector2(pc.x, pc.y), new Vector2(x, z)) <= 2.6f);
                    var pad = new BuildPad
                    {
                        Id = spec.Id,
                        X = x,
                        Z = z,
                        Zone = spec.Zone,
                        RoadCoverage = coverage,
                        WorldPos = pos,
                        PadMarker = marker,
                    };
                    _pads[pad.Id] = pad;
                    _padList.Add(pad);
                }
                else
                {
                    PlaceDecorTile(x, z, pos);
                }
            }
        }
        TowerDefenseRouteVisual.Create(_worldRoot, PathCells.Select(CellToWorld).ToArray(), 0.20f);
        Vector3 endPos = CellToWorld(PathCells[^1]);
        var crystal = InstantiateTile(_assets?.DetailCrystalLarge, endPos + new Vector3(0f, 0.25f, 0f), 0f);
        if (crystal is not null)
        {
            crystal.transform.localScale = Vector3.one * 1.45f;
            _homeCrystal = crystal.transform;
        }
    }

    private void PlaceDecorTile(int x, int z, Vector3 pos)
    {
        bool border = x == 0 || z == 0 || x == GridWidth - 1 || z == GridHeight - 1;
        int hash = (x * 31 + z * 17) % 10;
        GameObject? prefab = border
            ? (hash switch
            {
                0 or 4 => _assets?.TileTreeQuad,
                1 or 5 or 8 => _assets?.TileTreeDouble,
                2 or 6 => _assets?.TileRock,
                3 => _assets?.TileCrystal,
                _ => _assets?.TileTree,
            })
            : (hash is 2 or 7 ? _assets?.TileRock : _assets?.TileGrass);

        InstantiateTile(prefab ?? _assets?.TileGrass, pos, (hash % 4) * 90f);
    }

    private GameObject? InstantiateTile(GameObject? prefab, Vector3 pos, float yawDeg)
    {
        if (prefab is null) return null;
        var go = Instantiate(prefab, _worldRoot);
        go.transform.position = pos;
        go.transform.rotation = Quaternion.Euler(0f, yawDeg, 0f);
        ApplyKenneyMaterial(go);
        return go;
    }

    private TowerUnit CreateTowerVisual(BuildPad pad, TowerType type, int cost)
    {
        var (root, pivot) = TowerDefenseTowerVisual.Create(_dynamicRoot, pad.Id, pad.WorldPos, type, _assets);
        return new TowerUnit
        {
            Type = type,
            Level = 1,
            Targeting = type == TowerType.Laser ? TargetingMode.Strongest : TargetingMode.First,
            TotalInvested = cost,
            Root = root,
            TurretPivot = pivot,
        };
    }

    private void ApplyKenneyMaterial(GameObject go) =>
        TowerDefenseTowerVisual.ApplyMaterial(go, _assets?.KenneyMaterial);

    private static void SetUnlitColor(GameObject go, Color color)
    {
        var r = go.GetComponent<Renderer>();
        if (r is null) return;
        var shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
        if (shader is null) return;
        var mat = new Material(shader);
        mat.SetColor("_BaseColor", color);
        mat.color = color;
        r.material = mat;
    }

    public static Vector3 CellToWorld(Vector2Int cell) =>
        new(cell.x - (GridWidth - 1) * 0.5f, 0f, cell.y - (GridHeight - 1) * 0.5f);

    public static int GetBuildCost(TowerType type) => type switch
    {
        TowerType.Arrow => 60,
        TowerType.Frost => 80,
        TowerType.Cannon => 95,
        _ => 120,
    };

    public static int GetUpgradeCost(TowerType type, int currentLevel) =>
        Mathf.RoundToInt(GetBuildCost(type) * (currentLevel == 1 ? 0.8f : 1.25f));

    private static bool TryParseTowerType(string? name, out TowerType type)
    {
        switch (name?.Trim().ToLowerInvariant())
        {
            case "arrow" or "ballista":
                type = TowerType.Arrow; return true;
            case "cannon" or "artillery":
                type = TowerType.Cannon; return true;
            case "frost" or "ice" or "crystal":
                type = TowerType.Frost; return true;
            case "laser" or "turret" or "gatling":
                type = TowerType.Laser; return true;
            default:
                type = default; return false;
        }
    }

    private readonly record struct TowerStats(float Damage, float FireInterval, float Range);

    private static TowerStats GetTowerStats(TowerType type, int level)
    {
        float dmgMult = 1f + (level - 1) * 0.50f;
        float rateMult = 1f / (1f + (level - 1) * 0.16f);
        float rangeBonus = (level - 1) * 0.35f;

        return type switch
        {
            TowerType.Arrow => new(28f * dmgMult, 0.55f * rateMult, 3.3f + rangeBonus),
            TowerType.Cannon => new(52f * dmgMult, 1.35f * rateMult, 3.0f + rangeBonus),
            TowerType.Frost => new(16f * dmgMult, 1.15f * rateMult, 2.75f + rangeBonus),
            _ => new(24f * dmgMult, 0.28f * rateMult, 3.4f + rangeBonus),
        };
    }
}
