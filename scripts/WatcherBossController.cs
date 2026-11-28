#nullable enable
using System.Collections.Generic;
using Godot;

/// <summary>
/// The Watcher is an opt-in miniboss. It remains inert until struck by the
/// player, at which point MapGen grants it the single active boss encounter
/// slot and its music binding takes over the score. Attacks are intentionally
/// not owned here yet; this establishes the encounter and durability layer.
/// </summary>
public partial class WatcherBossController : CharacterBody2D, IDamageable
{
	private enum AttackState
	{
		Idle,
		TargetedMeteorVolley,
		MovingToCenterForRadialMeteor,
		RadialMeteorFormation,
		MovingToCenterForGodBeam,
		LockingGodBeam,
		FiringGodBeam,
	}

	[Signal] public delegate void EncounterStartedEventHandler();
	[Signal] public delegate void DefeatedEventHandler();

	// A level-five ship has 1.25 bullet damage. The 200-health Watcher therefore
	// lasts 160 player-gun hits at that point, while retaining a separate floor
	// that prevents future high-damage weapons from trivializing the encounter.
	[Export] public float BaseHealth { get; set; } = 200.0f;
	[Export(PropertyHint.Range, "1,200,1")] public int MinimumPlayerGunHits { get; set; } = 40;
	[Export(PropertyHint.Range, "0,20,0.01")] public float AttackStartDelaySeconds { get; set; } = 2.0f;
	[Export(PropertyHint.Range, "0,1,0.01")] public float PlayerSpeedFraction { get; set; } = 0.15f;
	[Export(PropertyHint.Range, "0.05,1,0.01")] public float ArenaRoamRadiusFraction { get; set; } = 0.25f;
	[Export] public int XpReward { get; set; } = 600;
	[Export(PropertyHint.Range, "0,1,0.01")] public float LargeXpPelletChance { get; set; } = 0.30f;
	[Export] public PackedScene? ThrownAsteroidScene { get; set; }
	[Export(PropertyHint.Range, "0,1,0.01")] public float TargetedMeteorAttackChance { get; set; } = 0.50f;
	[Export(PropertyHint.Range, "0,1,0.01")] public float RadialMeteorAttackChance { get; set; } = 0.25f;
	[Export(PropertyHint.Range, "0.1,10,0.01")] public float AttackCooldownSeconds { get; set; } = 2.5f;
	[Export] public int TargetedMeteorCount { get; set; } = 6;
	[Export(PropertyHint.Range, "0.05,2,0.01")] public float TargetedMeteorIntervalSeconds { get; set; } = 0.30f;
	[Export] public int RadialMeteorCount { get; set; } = 12;
	[Export(PropertyHint.Range, "0.05,1,0.01")] public float RadialMeteorSummonIntervalSeconds { get; set; } = 0.25f;
	[Export] public float ThrownMeteorSpeed { get; set; } = 350.0f;
	[Export(PropertyHint.Range, "0,2,0.01")] public float MeteorLaunchDelaySeconds { get; set; } = 0.50f;
	[Export(PropertyHint.Range, "1.25,5,0.01")] public float MeteorSummonMinimumRadiusMultiplier { get; set; } = 1.25f;
	[Export(PropertyHint.Range, "1.25,5,0.01")] public float MeteorSummonMaximumRadiusMultiplier { get; set; } = 1.50f;
	[Export(PropertyHint.Range, "1,180,1")] public float LockingConeDegrees { get; set; } = 20.0f;
	[Export(PropertyHint.Range, "1,180,1")] public float BeamConeDegrees { get; set; } = 90.0f;
	[Export(PropertyHint.Range, "0.1,10,0.01")] public float LockOnTelegraphSeconds { get; set; } = 1.50f;
	[Export(PropertyHint.Range, "0.01,1,0.01")] public float ConeGrowSeconds { get; set; } = 0.10f;
	[Export(PropertyHint.Range, "1,8,0.1")] public float ConeRangeMultiplier { get; set; } = 3.0f;
	[Export(PropertyHint.Range, "0.05,2,0.01")] public float BeamDamageIntervalSeconds { get; set; } = 0.25f;
	[Export] public float BeamDamagePerTick { get; set; } = 1.0f;
	[Export(PropertyHint.Range, "0.1,10,0.01")] public float BeamDamageActiveSeconds { get; set; } = 2.5f;
	[Export(PropertyHint.Range, "0.1,10,0.01")] public float BeamFadeOutSeconds { get; set; } = 2.5f;

	public bool IsEngaged { get; private set; }
	public bool IsDefeated => _defeated;
	public float Health => _health;
	public float MaxHealth => _maxHealth;
	public bool CanAttack => IsEngaged && _combatPresentationReady && _engagementElapsed >= AttackStartDelaySeconds;

	private float _health;
	private float _maxHealth;
	private bool _defeated;
	private MapGen? _mapGenerator;
	private PlayerController? _player;
	private BossMusicBinding? _musicBinding;
	private CameraFollowController? _cameraFollow;
	private ShaderMaterial? _hitFlashMaterial;
	private WatcherBossHealthBar? _healthBar;
	private float _hitFlashSeconds;
	private float _engagementElapsed;
	private bool _combatPresentationReady;
	private int _playerGunHitsTaken;
	private readonly RandomNumberGenerator _random = new();
	private AttackState _attackState;
	private float _attackCooldownRemaining;
	private float _attackStepRemaining;
	private int _meteorsRemaining;
	private readonly List<BossThrownAsteroidController> _radialMeteors = new();
	private int _radialSpawnIndex;
	private float _radialBaseAngle;
	private float _radialSummonDistance;
	private bool _radialOddIndexPassFirst;
	private bool _radialAwaitingRelease;
	private float _beamPhaseRemaining;
	private float _beamDamageElapsed;
	private float _coneGrowElapsed;
	private AudioStreamPlayer? _godBeamVoice;
	private bool _godBeamSoundFading;
	private Vector2 _beamDirection = Vector2.Up;
	private Vector2 _arenaCenter;
	private Vector2 _arenaMovementRadius;
	private Vector2 _movementTarget;
	private float _movementRetargetSeconds;
	private const float HitFlashDuration = 0.12f;

	public override void _Ready()
	{
		AddToGroup("boss");
		AddToGroup("watcher_boss");
		CollisionLayer = 1 << 2;
		CollisionMask = (1 << 0) | (1 << 1) | (1 << 2);
		_player = GetTree().GetFirstNodeInGroup("player") as PlayerController;
		_mapGenerator = GetTree().GetFirstNodeInGroup("map_generator") as MapGen;
		_musicBinding = GetNodeOrNull<BossMusicBinding>("BossMusic");
		ThrownAsteroidScene ??= GD.Load<PackedScene>("res://scenes/actors/BossThrownAsteroid.tscn");
		_random.Randomize();
		_arenaCenter = GlobalPosition;
		_arenaMovementRadius = GetArenaMovementRadius();
		_movementTarget = _arenaCenter;

		float bulletDamage = Mathf.Max(1.0f, _player?.BulletDamage ?? 1.0f);
		_maxHealth = Mathf.Max(Mathf.Max(1.0f, BaseHealth), bulletDamage * Mathf.Max(1, MinimumPlayerGunHits));
		_health = _maxHealth;

		Sprite2D sprite = GetNode<Sprite2D>("Sprite2D");
		if (sprite.Material is ShaderMaterial material)
		{
			_hitFlashMaterial = (ShaderMaterial)material.Duplicate();
			sprite.Material = _hitFlashMaterial;
			_hitFlashMaterial.SetShaderParameter("flash_amount", 0.0f);
		}
		SetProcess(false);
	}

	public override void _PhysicsProcess(double delta)
	{
		if (!IsEngaged || _defeated)
		{
			Velocity = Vector2.Zero;
			return;
		}
		ProcessArenaMovement((float)delta);
	}

	public override void _Process(double delta)
	{
		if (IsEngaged && !_defeated)
		{
			_engagementElapsed += (float)delta;
			ProcessAttacks((float)delta);
		}
		if (_hitFlashSeconds > 0.0f && _hitFlashMaterial != null)
		{
			_hitFlashSeconds = Mathf.Max(0.0f, _hitFlashSeconds - (float)delta);
			_hitFlashMaterial.SetShaderParameter("flash_amount", _hitFlashSeconds / HitFlashDuration);
		}
		if (!IsEngaged && _hitFlashSeconds <= 0.0f)
			SetProcess(false);
	}

	public override void _Draw()
	{
		float growProgress = GetConeGrowProgress();
		if (_attackState == AttackState.LockingGodBeam)
			DrawGradientCone(_beamDirection, LockingConeDegrees, GetBeamRange() * growProgress, 0.25f);
		else if (_attackState == AttackState.FiringGodBeam)
			DrawGradientCone(_beamDirection, BeamConeDegrees, GetBeamRange() * growProgress, GetBeamFadeOpacity());
	}

	public void TakeDamage(float amount, Node? source = null)
	{
		if (_defeated || amount <= 0.0f)
			return;
		// The Watcher does not activate from incidental collisions or other enemy
		// effects. A player bolt is the explicit decision to begin its encounter.
		if (source is not BulletController)
			return;

		if (!IsEngaged)
		{
			_mapGenerator ??= GetTree().GetFirstNodeInGroup("map_generator") as MapGen;
			if (_mapGenerator != null && !_mapGenerator.TryBeginWatcherEncounter(this))
				return;
			BeginEncounter();
		}
		// The opening shots deliberately trigger the cinematic but do not chip
		// health. The fight becomes damageable only after the camera is back on
		// the player, avoiding invisible/unclear hits during the reveal.
		if (!_combatPresentationReady)
		{
			FlashHit();
			return;
		}

		// Keep the health budget synchronized with the actual bolt damage at the
		// time of each hit. A Watcher spawned at level 5 may survive long enough
		// for the player to level further; it must not suddenly become a 10-hit
		// target merely because the player's gun was upgraded after it spawned.
		EnsureMinimumHitBudget(amount);
		_playerGunHitsTaken++;
		_health = Mathf.Max(0.0f, _health - amount);
		FlashHit();
		if (_health <= 0.0f && _playerGunHitsTaken >= Mathf.Max(1, MinimumPlayerGunHits))
			Defeat();
	}

	private void EnsureMinimumHitBudget(float boltDamage)
	{
		float requiredHealth = Mathf.Max(
			Mathf.Max(1.0f, BaseHealth),
			Mathf.Max(0.0f, boltDamage) * Mathf.Max(1, MinimumPlayerGunHits));
		if (requiredHealth <= _maxHealth)
			return;

		// Preserve damage already dealt while expanding the remaining pool. This
		// makes later gun upgrades extend the Watcher appropriately rather than
		// retroactively resetting the fight.
		_health += requiredHealth - _maxHealth;
		_maxHealth = requiredHealth;
	}

	private void BeginEncounter()
	{
		if (IsEngaged)
			return;
		IsEngaged = true;
		_engagementElapsed = 0.0f;
		_combatPresentationReady = false;
		_attackState = AttackState.Idle;
		_attackCooldownRemaining = 0.0f;
		SetProcess(true);
		_cameraFollow = _player?.GetNodeOrNull<CameraFollowController>("Camera2D");
		float revealDuration = _cameraFollow?.BossFocusTotalSeconds ?? AttackStartDelaySeconds;
		// Normal music begins fading now. Its hold is calibrated so the boss score
		// starts exactly when the camera has completed its two-second reveal.
		float musicSilenceDuration = Mathf.Max(0.0f, revealDuration - (_musicBinding?.ImmediateFadeOutSeconds ?? 0.0f));
		_musicBinding?.BeginBossMusic(musicSilenceDuration);
		if (_cameraFollow == null || !_cameraFollow.BeginBossFocus(this, BeginCombatPresentation))
			BeginCombatPresentation();
		EmitSignal(SignalName.EncounterStarted);
	}

	private void BeginCombatPresentation()
	{
		if (_defeated || !IsInstanceValid(this))
			return;
		_combatPresentationReady = true;
		ShowHealthBar();
	}

	private void Defeat()
	{
		if (_defeated)
			return;
		_defeated = true;
		_cameraFollow?.CancelBossFocus(this);
		_attackState = AttackState.Idle;
		QueueRedraw();
		if (IsInstanceValid(_healthBar))
			_healthBar?.QueueFree();
		_musicBinding?.EndBossMusic();
		_mapGenerator?.NotifyWatcherDefeated(this);
		// The Watcher is an asteroid-like miniboss, not an enemy ship. Keep its
		// temporary defeat feedback in that family until its bespoke death effect
		// and sound are authored with the rest of its attack set.
		SoundEffectsController.PlayOneShot(this, SoundEffectsController.Effect.AsteroidExplode);
		BreakEffectController.Spawn(this, GlobalPosition, 12);
		// Boss rewards may use the 15-value XP pellet, unlike ordinary enemies.
		// They burst out to the edge of the player's XP magnet field without ever
		// crossing it, so the full reward remains collectible.
		XpDropController.Spawn(
			this,
			GlobalPosition,
			Mathf.Max(0, XpReward),
			allowLargePellet: true,
			largePelletChance: LargeXpPelletChance,
			burstContainmentCenter: _player?.GlobalPosition,
			burstContainmentRadius: _player?.XpMagnetRadius ?? 0.0f);
		EmitSignal(SignalName.Defeated);
		QueueFree();
	}

	private void ShowHealthBar()
	{
		if (IsInstanceValid(_healthBar))
			return;
		CanvasLayer? ui = GetTree().CurrentScene?.GetNodeOrNull<CanvasLayer>("UI");
		if (ui == null)
			return;
		_healthBar = new WatcherBossHealthBar
		{
			Watcher = this
		};
		// Encounter setup happens immediately before the initiating bolt removes
		// HP. Priming the full value makes that very first hit animate exactly like
		// the rest of the boss's batched multi-hit damage.
		_healthBar.PrimeFullHealth(_maxHealth);
		ui.AddChild(_healthBar);
		_healthBar.FadeIn(0.25f);
	}

	private void FlashHit()
	{
		if (_hitFlashMaterial == null)
			return;
		_hitFlashSeconds = HitFlashDuration;
		_hitFlashMaterial.SetShaderParameter("flash_color", Colors.White);
		_hitFlashMaterial.SetShaderParameter("flash_amount", 1.0f);
		SetProcess(true);
	}

	private void ProcessArenaMovement(float delta)
	{
		// The broad radial burst and the beam are most readable from the middle of
		// the cleared arena. Targeted meteor volleys and idle time may roam slowly.
		bool favorCenter = _attackState is AttackState.MovingToCenterForRadialMeteor
			or AttackState.RadialMeteorFormation
			or AttackState.MovingToCenterForGodBeam
			or AttackState.LockingGodBeam
			or AttackState.FiringGodBeam;
		if (favorCenter)
			_movementTarget = _arenaCenter;
		else
		{
			_movementRetargetSeconds -= delta;
			if (_movementRetargetSeconds <= 0.0f
				|| GlobalPosition.DistanceTo(_movementTarget) <= 10.0f)
				ChooseArenaRoamTarget();
		}

		bool holdingAtCenter = _attackState is AttackState.RadialMeteorFormation
			or AttackState.LockingGodBeam
			or AttackState.FiringGodBeam;
		float speed = holdingAtCenter
			? 0.0f
			: Mathf.Max(0.0f, (_player?.MoveSpeed ?? 255.0f)
				* Mathf.Clamp(PlayerSpeedFraction, 0.0f, 1.0f));
		Vector2 toTarget = GlobalPosition.DirectionTo(_movementTarget);
		if (speed <= 0.0f || toTarget.LengthSquared() <= Mathf.Epsilon)
		{
			Velocity = Velocity.MoveToward(Vector2.Zero, speed * 4.0f * delta);
		}
		else
		{
			// A short ramp preserves the deliberate, floating feel of the Watcher
			// instead of making its path change snap from one direction to another.
			Velocity = Velocity.MoveToward(toTarget * speed, speed * 2.5f * delta);
		}
		MoveAndSlide();
		ConstrainToArena();
	}

	private void PrioritizeArenaCenter()
	{
		_movementTarget = _arenaCenter;
		_movementRetargetSeconds = 0.0f;
	}

	private void ChooseArenaRoamTarget()
	{
		float radiusFraction = Mathf.Clamp(ArenaRoamRadiusFraction, 0.05f, 1.0f)
			* Mathf.Sqrt(_random.Randf());
		float angle = _random.RandfRange(0.0f, Mathf.Tau);
		_movementTarget = _arenaCenter + new Vector2(
			Mathf.Cos(angle) * _arenaMovementRadius.X * radiusFraction,
			Mathf.Sin(angle) * _arenaMovementRadius.Y * radiusFraction);
		_movementRetargetSeconds = _random.RandfRange(2.5f, 4.5f);
	}

	private Vector2 GetArenaMovementRadius()
	{
		Vector2 fullArena = _mapGenerator?.ChunkSize ?? Vector2.Zero;
		if (fullArena.X <= 0.0f || fullArena.Y <= 0.0f)
			fullArena = GetViewportRect().Size;
		float edgeMargin = GetWatcherVisualRadius() + 6.0f;
		return new Vector2(
			Mathf.Max(32.0f, fullArena.X * 0.5f - edgeMargin),
			Mathf.Max(32.0f, fullArena.Y * 0.5f - edgeMargin));
	}

	private void ConstrainToArena()
	{
		Vector2 relative = GlobalPosition - _arenaCenter;
		float normalizedDistance = relative.X * relative.X / (_arenaMovementRadius.X * _arenaMovementRadius.X)
			+ relative.Y * relative.Y / (_arenaMovementRadius.Y * _arenaMovementRadius.Y);
		if (normalizedDistance <= 1.0f)
			return;
		GlobalPosition = _arenaCenter + relative / Mathf.Sqrt(normalizedDistance);
		Velocity = Velocity * 0.5f;
	}

	private void ProcessAttacks(float delta)
	{
		if (_player == null || _player.IsDead || !CanAttack)
		{
			if (_attackState is AttackState.LockingGodBeam or AttackState.FiringGodBeam)
			{
				// Do not leave the beam's one-shot playing if its attack is cancelled
				// (for example, because the player was destroyed mid-beam).
				if (_attackState == AttackState.FiringGodBeam && !_godBeamSoundFading)
				{
					_godBeamSoundFading = true;
					SoundEffectsController.FadeOutVoice(_godBeamVoice, 0.15f);
				}
				_attackState = AttackState.Idle;
				QueueRedraw();
			}
			return;
		}

		switch (_attackState)
		{
			case AttackState.Idle:
				_attackCooldownRemaining -= delta;
				if (_attackCooldownRemaining <= 0.0f)
					ChooseNextAttack();
				break;
			case AttackState.TargetedMeteorVolley:
				ProcessTargetedMeteorVolley(delta);
				break;
			case AttackState.MovingToCenterForRadialMeteor:
				if (HasReachedArenaCenter())
					BeginRadialMeteorFormation();
				break;
			case AttackState.RadialMeteorFormation:
				ProcessRadialMeteorFormation(delta);
				break;
			case AttackState.MovingToCenterForGodBeam:
				if (HasReachedArenaCenter())
					BeginGodBeamLock();
				break;
			case AttackState.LockingGodBeam:
				ProcessGodBeamLock(delta);
				break;
			case AttackState.FiringGodBeam:
				ProcessGodBeamFire(delta);
				break;
		}
	}

	private bool HasReachedArenaCenter()
	{
		const float centerTolerance = 3.0f;
		if (GlobalPosition.DistanceTo(_arenaCenter) > centerTolerance)
			return false;
		GlobalPosition = _arenaCenter;
		Velocity = Vector2.Zero;
		return true;
	}

	private void ChooseNextAttack()
	{
		float targetedChance = Mathf.Clamp(TargetedMeteorAttackChance, 0.0f, 1.0f);
		float radialChance = Mathf.Clamp(RadialMeteorAttackChance, 0.0f, 1.0f - targetedChance);
		float roll = _random.Randf();
		if (roll < targetedChance)
			StartTargetedMeteorVolley();
		else if (roll < targetedChance + radialChance)
			StartRadialMeteorBurst();
		else
			StartGodBeamLock();
	}

	private void StartTargetedMeteorVolley()
	{
		_attackState = AttackState.TargetedMeteorVolley;
		_meteorsRemaining = Mathf.Max(1, TargetedMeteorCount);
		_attackStepRemaining = 0.0f;
	}

	private void ProcessTargetedMeteorVolley(float delta)
	{
		_attackStepRemaining -= delta;
		while (_meteorsRemaining > 0 && _attackStepRemaining <= 0.0f)
		{
			Vector2? spawnPosition = GetRandomMeteorSpawnPosition();
			if (spawnPosition != null)
			{
				Vector2 throwDirection = GetPredictedPlayerDirection(spawnPosition.Value);
				SpawnThrownMeteor(spawnPosition.Value, throwDirection, MeteorLaunchDelaySeconds, homeOnPlayer: true);
			}
			_meteorsRemaining--;
			_attackStepRemaining += Mathf.Max(0.05f, TargetedMeteorIntervalSeconds);
		}
		if (_meteorsRemaining <= 0)
			FinishAttack();
	}

	private void StartRadialMeteorBurst()
	{
		PrioritizeArenaCenter();
		_attackState = AttackState.MovingToCenterForRadialMeteor;
	}

	private void BeginRadialMeteorFormation()
	{
		_attackState = AttackState.RadialMeteorFormation;
		_radialMeteors.Clear();
		_radialSpawnIndex = 0;
		_radialBaseAngle = _random.RandfRange(0.0f, Mathf.Tau);
		_radialSummonDistance = GetRandomMeteorSummonDistance();
		// Half of radial attacks fill the circle in numerical order; the other
		// half create an alternating spoke pattern (0,2,4... then 1,3,5...).
		_radialOddIndexPassFirst = _random.Randf() < 0.5f;
		_radialAwaitingRelease = false;
		_attackStepRemaining = 0.0f;
	}

	private void ProcessRadialMeteorFormation(float delta)
	{
		int count = Mathf.Max(1, RadialMeteorCount);
		if (!_radialAwaitingRelease)
		{
			_attackStepRemaining -= delta;
			while (_radialSpawnIndex < count && _attackStepRemaining <= 0.0f)
			{
				int circleIndex = GetRadialCircleIndex(_radialSpawnIndex, count, _radialOddIndexPassFirst);
				Vector2 direction = Vector2.FromAngle(_radialBaseAngle + Mathf.Tau * circleIndex / count);
				Vector2 spawnPosition = GlobalPosition + direction * _radialSummonDistance;
				BossThrownAsteroidController? asteroid = SpawnThrownMeteor(spawnPosition, direction, MeteorLaunchDelaySeconds, launchWhenSummoned: false);
				if (asteroid != null)
					_radialMeteors.Add(asteroid);
				_radialSpawnIndex++;
				_attackStepRemaining += Mathf.Max(0.05f, RadialMeteorSummonIntervalSeconds);
			}
			if (_radialSpawnIndex < count)
				return;
			// The final meteor still needs its half-second fade. Only after every
			// member is visible do all twelve receive the same release command.
			_radialAwaitingRelease = true;
			_attackStepRemaining = Mathf.Max(0.0f, MeteorLaunchDelaySeconds);
			return;
		}

		_attackStepRemaining -= delta;
		if (_attackStepRemaining > 0.0f)
			return;
		foreach (BossThrownAsteroidController asteroid in _radialMeteors)
		{
			if (IsInstanceValid(asteroid))
				asteroid.TriggerLaunch();
		}
		_radialMeteors.Clear();
		FinishAttack();
	}

	private static int GetRadialCircleIndex(int spawnIndex, int count, bool alternatePasses)
	{
		if (!alternatePasses)
			return spawnIndex;
		int firstPassCount = (count + 1) / 2;
		return spawnIndex < firstPassCount
			? spawnIndex * 2
			: (spawnIndex - firstPassCount) * 2 + 1;
	}

	private void StartGodBeamLock()
	{
		PrioritizeArenaCenter();
		_attackState = AttackState.MovingToCenterForGodBeam;
	}

	private void BeginGodBeamLock()
	{
		_attackState = AttackState.LockingGodBeam;
		_beamDirection = GetPlayerDirection();
		// LockOn.wav includes silent tail material. The audible warning itself is
		// intentionally a one-second tracking window, not the imported file length.
		_beamPhaseRemaining = Mathf.Max(0.1f, LockOnTelegraphSeconds);
		_coneGrowElapsed = 0.0f;
		SoundEffectsController.PlayOneShot(this, SoundEffectsController.Effect.LockOn);
		QueueRedraw();
	}

	private void ProcessGodBeamLock(float delta)
	{
		// LockOn.wav is the authored telegraph duration. During its entire sound
		// the narrow cone follows the player, then freezes at their position when
		// the actual beam starts.
		_beamDirection = GetPlayerDirection();
		_coneGrowElapsed += delta;
		_beamPhaseRemaining -= delta;
		if (_beamPhaseRemaining > 0.0f)
		{
			QueueRedraw();
			return;
		}
		_attackState = AttackState.FiringGodBeam;
		_beamPhaseRemaining = Mathf.Max(0.1f, BeamDamageActiveSeconds) + Mathf.Max(0.1f, BeamFadeOutSeconds);
		_beamDamageElapsed = 0.0f;
		_coneGrowElapsed = 0.0f;
		_godBeamSoundFading = false;
		_godBeamVoice = SoundEffectsController.PlayOneShot(this, SoundEffectsController.Effect.GodBeam);
		QueueRedraw();
	}

	private void ProcessGodBeamFire(float delta)
	{
		_beamPhaseRemaining -= delta;
		float fadeDuration = Mathf.Max(0.1f, BeamFadeOutSeconds);
		bool damageActive = _beamPhaseRemaining > fadeDuration;
		if (damageActive)
		{
			_beamDamageElapsed += delta;
			float interval = Mathf.Max(0.01f, BeamDamageIntervalSeconds);
			while (_beamDamageElapsed >= interval)
			{
				_beamDamageElapsed -= interval;
				ApplyGodBeamDamage();
			}
		}
		else if (!_godBeamSoundFading)
		{
			_godBeamSoundFading = true;
			SoundEffectsController.FadeOutVoice(_godBeamVoice, fadeDuration);
		}
		_coneGrowElapsed += delta;
		if (_beamPhaseRemaining <= 0.0f)
		{
			FinishAttack();
			return;
		}
		QueueRedraw();
	}

	private void FinishAttack()
	{
		_attackState = AttackState.Idle;
		_attackCooldownRemaining = Mathf.Max(0.1f, AttackCooldownSeconds);
		QueueRedraw();
	}

	private float GetBeamFadeOpacity()
	{
		if (_attackState != AttackState.FiringGodBeam)
			return 1.0f;
		float fadeDuration = Mathf.Max(0.1f, BeamFadeOutSeconds);
		return _beamPhaseRemaining >= fadeDuration
			? 1.0f
			: Mathf.Clamp(_beamPhaseRemaining / fadeDuration, 0.0f, 1.0f);
	}

	private BossThrownAsteroidController? SpawnThrownMeteor(Vector2 spawnPosition, Vector2 direction, float launchDelay, bool launchWhenSummoned = true, bool homeOnPlayer = false)
	{
		if (ThrownAsteroidScene == null || direction.LengthSquared() <= Mathf.Epsilon)
			return null;
		Node parent = GetTree().CurrentScene ?? GetParent() ?? this;
		BossThrownAsteroidController asteroid = ThrownAsteroidScene.Instantiate<BossThrownAsteroidController>();
		asteroid.GlobalPosition = spawnPosition;
		parent.AddChild(asteroid);
		asteroid.Initialize(direction, ThrownMeteorSpeed, launchDelay, launchWhenSummoned);
		if (homeOnPlayer && _player != null)
			asteroid.ConfigureHoming(_player, GlobalPosition, GetWatcherVisualRadius() + GetMeteorVisualRadius() + 2.0f);
		SoundEffectsController.PlayOneShot(this, SoundEffectsController.Effect.SummonAsteroid);
		return asteroid;
	}

	private Vector2 GetPredictedPlayerDirection(Vector2 origin)
	{
		if (_player == null)
			return Vector2.Up;
		float distance = origin.DistanceTo(_player.GlobalPosition);
		float travelTime = distance / Mathf.Max(1.0f, ThrownMeteorSpeed);
		Vector2 predictedPosition = _player.GlobalPosition + _player.Velocity * Mathf.Clamp(travelTime, 0.0f, 1.5f);
		Vector2 direction = origin.DirectionTo(predictedPosition);
		return direction.LengthSquared() > Mathf.Epsilon ? direction : Vector2.Up;
	}

	private Vector2? GetRandomMeteorSpawnPosition()
	{
		float meteorDiameter = GetMeteorVisualRadius() * 2.0f + 2.0f;
		for (int attempt = 0; attempt < 16; attempt++)
		{
			Vector2 candidate = GlobalPosition + Vector2.FromAngle(_random.RandfRange(0.0f, Mathf.Tau)) * GetRandomMeteorSummonDistance();
			if (IsMeteorSpawnPositionFree(candidate, meteorDiameter))
				return candidate;
		}
		return null;
	}

	private float GetRandomMeteorSummonDistance()
	{
		float watcherRadius = GetWatcherVisualRadius();
		float meteorRadius = GetMeteorVisualRadius();
		float minimumMultiplier = Mathf.Clamp(MeteorSummonMinimumRadiusMultiplier, 1.25f, 5.0f);
		float maximumMultiplier = Mathf.Clamp(MeteorSummonMaximumRadiusMultiplier, minimumMultiplier, 5.0f);
		float minimumDistance = Mathf.Max(watcherRadius * minimumMultiplier, watcherRadius + meteorRadius + 2.0f);
		float maximumDistance = Mathf.Max(minimumDistance, watcherRadius * maximumMultiplier);
		return _random.RandfRange(minimumDistance, maximumDistance);
	}

	private float GetWatcherVisualRadius()
	{
		Sprite2D? sprite = GetNodeOrNull<Sprite2D>("Sprite2D");
		if (sprite?.Texture != null)
		{
			Vector2 textureSize = sprite.Texture.GetSize() * new Vector2(Mathf.Abs(sprite.Scale.X), Mathf.Abs(sprite.Scale.Y));
			return Mathf.Max(textureSize.X, textureSize.Y) * 0.5f;
		}
		return 48.0f;
	}

	private static float GetMeteorVisualRadius()
	{
		Texture2D? meteor = GD.Load<Texture2D>("res://Sprites/meteor1.png");
		if (meteor != null)
			return Mathf.Max(meteor.GetSize().X, meteor.GetSize().Y) * 0.5f;
		return 16.0f;
	}

	private bool IsMeteorSpawnPositionFree(Vector2 position, float minimumDistance)
	{
		foreach (Node node in GetTree().GetNodesInGroup("boss_thrown_meteor"))
		{
			if (node is Node2D meteor && IsInstanceValid(meteor) && meteor.GlobalPosition.DistanceTo(position) < minimumDistance)
				return false;
		}
		return true;
	}

	private Vector2 GetPlayerDirection()
	{
		if (_player == null)
			return Vector2.Up;
		Vector2 direction = GlobalPosition.DirectionTo(_player.GlobalPosition);
		return direction.LengthSquared() > Mathf.Epsilon ? direction : Vector2.Up;
	}

	private bool IsPlayerInsideBeam()
	{
		if (_player == null || _player.IsDead)
			return false;
		return IsPositionInsideBeam(_player.GlobalPosition);
	}

	private void ApplyGodBeamDamage()
	{
		float damage = Mathf.Max(0.0f, BeamDamagePerTick);
		if (damage <= 0.0f)
			return;
		if (IsPlayerInsideBeam())
		{
			_player!.TakeDamage(damage);
			SoundEffectsController.PlayOneShot(this, SoundEffectsController.Effect.ShipHit);
		}

		// The Watcher's beam is an arena hazard. Hostile ships and trackers caught
		// inside it take the same tick damage as the player; ship shields absorb it
		// first, matching the player-facing beam behavior.
		foreach (Node node in GetTree().GetNodesInGroup("enemy_ship"))
		{
			if (node is EnemyShipController enemyShip
				&& IsInstanceValid(enemyShip)
				&& IsPositionInsideBeam(enemyShip.GlobalPosition))
				enemyShip.TakeDamage(damage, this, damageShield: true);
		}
		foreach (Node node in GetTree().GetNodesInGroup("tracker"))
		{
			if (node is ActiveEnemyController tracker
				&& IsInstanceValid(tracker)
				&& IsPositionInsideBeam(tracker.GlobalPosition))
				tracker.TakeDamage(damage, this);
		}
	}

	private bool IsPositionInsideBeam(Vector2 position)
	{
		Vector2 offset = position - GlobalPosition;
		if (offset.LengthSquared() > GetBeamRange() * GetBeamRange())
			return false;
		if (offset.LengthSquared() <= Mathf.Epsilon)
			return true;
		float halfAngleRadians = Mathf.DegToRad(Mathf.Clamp(BeamConeDegrees, 1.0f, 180.0f) * 0.5f);
		return _beamDirection.Dot(offset.Normalized()) >= Mathf.Cos(halfAngleRadians);
	}

	private float GetBeamRange()
	{
		Camera2D? camera = GetViewport().GetCamera2D();
		Vector2 visibleSize = GetViewportRect().Size * (camera?.Zoom ?? Vector2.One);
		// This intentionally reaches well beyond the one-viewport Watcher arena.
		return visibleSize.Length() * 0.5f * Mathf.Max(1.0f, ConeRangeMultiplier);
	}

	private float GetConeGrowProgress()
	{
		float duration = Mathf.Max(0.001f, ConeGrowSeconds);
		float t = Mathf.Clamp(_coneGrowElapsed / duration, 0.0f, 1.0f);
		return t * t * (3.0f - 2.0f * t);
	}

	private void DrawGradientCone(Vector2 direction, float degrees, float range, float centerOpacity)
	{
		if (range <= 0.01f || centerOpacity <= 0.0f)
			return;
		float halfRadians = Mathf.DegToRad(Mathf.Clamp(degrees, 1.0f, 180.0f) * 0.5f);
		const int radialSteps = 24;
		int arcSteps = Mathf.Max(2, Mathf.CeilToInt(degrees / 8.0f));
		float centerAngle = direction.Angle();
		for (int radial = 0; radial < radialSteps; radial++)
		{
			float innerFraction = radial / (float)radialSteps;
			float outerFraction = (radial + 1) / (float)radialSteps;
			float innerRange = range * innerFraction;
			float outerRange = range * outerFraction;
			// A quadratic falloff keeps the center luminous while the remote end
			// becomes completely transparent instead of ending as a hard triangle.
			float alpha = centerOpacity * Mathf.Pow(1.0f - innerFraction, 2.0f);
			Vector2[] points = new Vector2[(arcSteps + 1) * 2];
			for (int index = 0; index <= arcSteps; index++)
			{
				float t = index / (float)arcSteps;
				float angle = centerAngle - halfRadians + halfRadians * 2.0f * t;
				points[index] = Vector2.FromAngle(angle) * innerRange;
				points[points.Length - 1 - index] = Vector2.FromAngle(angle) * outerRange;
			}
			DrawColoredPolygon(points, new Color(1.0f, 0.86f, 0.12f, alpha));
		}
	}
}
