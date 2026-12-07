#nullable enable
using System.Collections.Generic;
using Godot;

/// <summary>Handles player movement, cursor aiming, and firing reusable bullet scenes.</summary>
	public partial class PlayerController : CharacterBody2D
{
	[Signal] public delegate void DamagedEventHandler(float amount, float remainingHealth);
	[Signal] public delegate void DiedEventHandler();
	[Export] public float MoveSpeed { get; set; } = 255.0f;
	[Export] public float FireCooldownSeconds { get; set; } = 0.16f;
	[Export] public float BulletSpeed { get; set; } = 630.0f;
	[Export] public float MuzzleOffset { get; set; } = 26.0f;
	[Export] public PackedScene? BulletScene { get; set; }
	[Export] public float MaxHealth { get; set; } = 20.0f;
	[Export] public float MaxShield { get; set; } = 20.0f;
	[Export] public float ShieldRegenDelaySeconds { get; set; } = 5.0f;
	[Export] public float ShieldRegenDurationSeconds { get; set; } = 5.0f;
	[Export] public float CoastStopSeconds { get; set; } = 10.0f;
	[Export] public float DirectionChangeSeconds { get; set; } = 0.9f;
	[Export] public float ForwardSpeedMultiplier { get; set; } = 1.0f;
	[Export] public float StrafeSpeedMultiplier { get; set; } = 0.75f;
	[Export] public float ReverseSpeedMultiplier { get; set; } = 0.60f;
	[Export(PropertyHint.Range, "0,1,0.01")] public float GlancingAsteroidSpeedRetention { get; set; } = 0.90f;
	[Export(PropertyHint.Range, "0,1,0.01")] public float HeadOnAsteroidSpeedRetention { get; set; } = 0.50f;
	[Export] public float MouseMovementInfluence { get; set; } = 0.35f;
	[Export] public float LowMagnetSpeed { get; set; } = 120.0f;
	[Export] public float HighMagnetSpeed { get; set; } = 300.0f;
	[Export] public float BulletDamage { get; private set; } = 1.0f;

	public float Health { get; private set; }
	public float Shield { get; private set; }
	public int Resources { get; private set; }
	/// <summary>The current camera-covering XP collection radius in world units.</summary>
	public float XpMagnetRadius => IsInstanceValid(_xpMagnetShape) ? _xpMagnetShape.Radius : 0.0f;
	public bool IsDead => Health <= 0.0f;

	private Timer _fireCooldown = null!;
	private Marker2D _muzzle = null!;
	private Area2D _lowMagnetField = null!;
	private Area2D _highMagnetField = null!;
	private Area2D _xpMagnetField = null!;
	private CircleShape2D _xpMagnetShape = null!;
	// Reused every physics tick. Magnetism only needs a per-tick de-duplication
	// set; allocating one here was creating avoidable garbage during movement.
	private readonly HashSet<IMagnetizableDrop> _attractedDrops = new();
	private Sprite2D _crosshair = null!;
	private ShaderMaterial? _hitFlashMaterial;
	private float _hitFlashSeconds;
	private float _hitFlashHoldSeconds;
	private const float HitFlashDuration = 0.12f;
	// The cyan repair tint fades continuously across the same duration as the
	// 0.25-second health-cell growth animation.
	private const float RepairFlashDuration = 0.25f;
	private float _currentHitFlashDuration = HitFlashDuration;
	private float _secondsSinceShieldHit;
	private bool _shieldRechargeSoundActive;
	private bool _shieldAlarmSoundActive;
	private float _startingMaxHealth;
	private float _startingMaxShield;
	private float _startingBulletDamage;

	public override void _Ready()
	{
		AddToGroup("player");
		// Scaling is relative to the values configured on the starting ship, so
		// scene balance changes automatically carry through to the level caps.
		_startingMaxHealth = MaxHealth;
		_startingMaxShield = MaxShield;
		_startingBulletDamage = BulletDamage;
		Health = Mathf.Max(1.0f, MaxHealth);
		Shield = Mathf.Max(0.0f, MaxShield);
		_fireCooldown = GetNode<Timer>("FireCooldown");
		_muzzle = GetNode<Marker2D>("Cursor");
		_lowMagnetField = GetNode<Area2D>("LowMagnetField");
		_highMagnetField = GetNode<Area2D>("HighMagnetField");
		_xpMagnetField = GetNode<Area2D>("XpMagnetField");
		_xpMagnetShape = (CircleShape2D)GetNode<CollisionShape2D>("XpMagnetField/CollisionShape2D").Shape;
		_crosshair = GetNode<Sprite2D>("Crosshair");
		Sprite2D sprite = GetNode<Sprite2D>("Sprite2D");
		if (sprite.Material is ShaderMaterial material)
		{
			_hitFlashMaterial = (ShaderMaterial)material.Duplicate();
			sprite.Material = _hitFlashMaterial;
			_hitFlashMaterial.SetShaderParameter("flash_amount", 0.0f);
			AudioSettings? settings = GetNodeOrNull<AudioSettings>("/root/AudioSettings");
			if (settings != null)
			{
				_hitFlashMaterial.SetShaderParameter("hue_shift", settings.ShipHue);
				_hitFlashMaterial.SetShaderParameter("saturation", settings.ShipSaturation);
			}
		}
		_fireCooldown.WaitTime = FireCooldownSeconds;
		_fireCooldown.OneShot = true;
		// The ship artwork faces local up; the rotation correction maps this to the aim direction.
		_muzzle.Position = Vector2.Up * MuzzleOffset;
		UpdateXpMagnetCoverage();

		// Keep the exported reference editor-configurable, but recover if the
		// serialized C# property is missing or stale in the scene file.
		BulletScene ??= GD.Load<PackedScene>("res://scenes/combat/Bullet.tscn");
		if (BulletScene == null)
			GD.PrintErr("PlayerController could not load Bullet.tscn.");
		Input.MouseMode = Input.MouseModeEnum.Hidden;
	}

	public override void _ExitTree()
	{
		Input.MouseMode = Input.MouseModeEnum.Visible;
	}

	public void TakeDamage(float amount, bool bypassShield = false)
	{
		if (amount <= 0.0f || Health <= 0.0f)
			return;
		// Any fresh hit restarts the recharge delay, so its sound must be cut
		// immediately rather than continuing through the interruption.
		if (_shieldRechargeSoundActive)
		{
			SoundEffectsController.StopShieldRecharge(this);
			_shieldRechargeSoundActive = false;
		}
		_secondsSinceShieldHit = 0.0f;
		bool shieldWasAboveZero = Shield > 0.001f;
		float remainingDamage = amount;
		if (!bypassShield && Shield > 0.0f)
		{
			float shieldDamage = Mathf.Min(Shield, remainingDamage);
			Shield -= shieldDamage;
			remainingDamage -= shieldDamage;
		}
		Health = Mathf.Max(0.0f, Health - remainingDamage);
		// Trigger the alarm on the exact hit that takes the shield to zero. The
		// regular Process check below remains as a safeguard for any future code
		// path that modifies shield directly.
		if (Health > 0.0f && MaxShield > 0.0f && shieldWasAboveZero && Shield <= 0.001f)
		{
			StartShieldAlarm();
			_shieldAlarmSoundActive = true;
		}
		FlashHit(new Color("ff2638"));
		EmitSignal(SignalName.Damaged, amount, Health);
		if (Health <= 0.0f)
		{
			StopShieldAlarmImmediately();
			_shieldAlarmSoundActive = false;
			SoundEffectsController.PlayOneShot(this, SoundEffectsController.Effect.ShipExplode, -100.0f);
			DeathExplosionController.Spawn(this, GlobalPosition, GlobalRotation);
			EmitSignal(SignalName.Died);
			Visible = false;
			CollisionLayer = 0;
			CollisionMask = 0;
			SetPhysicsProcess(false);
		}
	}

	public override void _Process(double delta)
	{
		float step = (float)delta;
		UpdateShieldAlarmState();
		UpdateShieldRegeneration(step);
		_crosshair.GlobalPosition = GetGlobalMousePosition();
		if (_hitFlashMaterial == null)
			return;
		if (_hitFlashHoldSeconds > 0.0f)
		{
			_hitFlashHoldSeconds = Mathf.Max(0.0f, _hitFlashHoldSeconds - step);
			_hitFlashMaterial.SetShaderParameter("flash_amount", 1.0f);
			return;
		}
		if (_hitFlashSeconds <= 0.0f)
			return;

		_hitFlashSeconds = Mathf.Max(0.0f, _hitFlashSeconds - step);
		_hitFlashMaterial.SetShaderParameter("flash_amount", _hitFlashSeconds / _currentHitFlashDuration);
	}

	private void UpdateShieldRegeneration(float delta)
	{
		if (IsDead || Shield >= MaxShield || MaxShield <= 0.0f)
			return;
		_secondsSinceShieldHit += delta;
		if (_secondsSinceShieldHit < ShieldRegenDelaySeconds)
			return;

		float regenerationPerSecond = MaxShield / Mathf.Max(0.1f, ShieldRegenDurationSeconds);
		if (!_shieldRechargeSoundActive)
		{
			FadeOutShieldAlarm();
			SoundEffectsController.StartShieldRecharge(this);
			_shieldRechargeSoundActive = true;
			_shieldAlarmSoundActive = false;
		}
		Shield = Mathf.Min(MaxShield, Shield + regenerationPerSecond * delta);
		if (Shield >= MaxShield)
		{
			Shield = MaxShield;
			SoundEffectsController.StopShieldRecharge(this);
			_shieldRechargeSoundActive = false;
		}
	}

	private void UpdateShieldAlarmState()
	{
		bool shieldsDepleted = !IsDead && MaxShield > 0.0f && Shield <= 0.001f;
		if (shieldsDepleted && !_shieldAlarmSoundActive)
		{
			StartShieldAlarm();
			_shieldAlarmSoundActive = true;
		}
		else if (!shieldsDepleted && _shieldAlarmSoundActive)
		{
			FadeOutShieldAlarm();
			_shieldAlarmSoundActive = false;
		}
	}

	private void StartShieldAlarm()
	{
		// Use the shared SFX voice: it is routed through the same SFX bus and
		// lifetime management as the sounds that already play successfully.
		SoundEffectsController.StartShieldAlarm(this);
	}

	private void FadeOutShieldAlarm()
	{
		SoundEffectsController.FadeOutShieldAlarm(this);
	}

	private void StopShieldAlarmImmediately()
	{
		// A dead player never needs the warning; beginning its normal fade is
		// sufficient and avoids an orphaned looping voice.
		SoundEffectsController.FadeOutShieldAlarm(this);
	}

	private void FlashHit(Color color, float duration = HitFlashDuration, float holdDuration = 0.0f)
	{
		if (_hitFlashMaterial == null)
			return;

		_currentHitFlashDuration = Mathf.Max(0.01f, duration);
		_hitFlashSeconds = _currentHitFlashDuration;
		_hitFlashHoldSeconds = Mathf.Max(0.0f, holdDuration);
		_hitFlashMaterial.SetShaderParameter("flash_color", color);
		_hitFlashMaterial.SetShaderParameter("flash_amount", 1.0f);
	}

	public void AddResources(int amount)
	{
		if (amount > 0)
			Resources += amount;
	}

	/// <summary>Applies the same resource, repair, and SFX behavior as a yellow repair pellet.</summary>
	public bool CollectRepairPellet(int amount)
	{
		if (amount <= 0 || IsDead)
			return false;
		AddResources(amount);
		bool repairedHealth = RecoverHealth(1.0f);
		// A repair pellet also jump-starts shield recovery. This deliberately clears
		// any remaining post-hit delay even when the pellet cannot restore hull HP,
		// so the normal pickup and development-mode F2 simulation match exactly.
		StartShieldRegenerationImmediately();
		SoundEffectsController.PlayOneShot(
			this,
			repairedHealth
				? SoundEffectsController.Effect.RepairPelletCollectAndRepair
				: SoundEffectsController.Effect.RepairPelletCollect,
			gainDb: 12.2f);
		return repairedHealth;
	}

	private void StartShieldRegenerationImmediately()
	{
		if (Shield >= MaxShield || MaxShield <= 0.0f)
			return;
		_secondsSinceShieldHit = Mathf.Max(0.0f, ShieldRegenDelaySeconds);
		// Starting with a zero delta begins the recharge sound and fades a depleted
		// shield's alarm now; the normal Process tick applies the first recharge
		// amount on the following frame at the unchanged regeneration speed.
		UpdateShieldRegeneration(0.0f);
	}

	public bool RecoverHealth(float amount)
	{
		if (amount <= 0.0f || IsDead)
			return false;

		float previousHealth = Health;
		Health = Mathf.Min(Mathf.Max(1.0f, MaxHealth), Health + amount);
		if (Health > previousHealth)
		{
			FlashHit(new Color("26cfff"), RepairFlashDuration);
			return true;
		}
		return false;
	}

#if DEBUG
	public void DebugTakeDamageToLowHealth()
	{
		if (IsDead || Health <= 6.0f)
			return;
		float damage = Health - 6.0f;
		TakeDamage(damage, bypassShield: true);
		SoundEffectsController.PlayOneShot(this, SoundEffectsController.Effect.ShipHit);
	}

	public void DebugPopShieldsWithBoltDamage()
	{
		if (IsDead || Shield <= 0.001f)
			return;
		// Match an enemy bolt: standard shield damage followed by the normal
		// player-impact sound, leaving hull HP untouched when the shield absorbs it.
		TakeDamage(Shield);
		SoundEffectsController.PlayOneShot(this, SoundEffectsController.Effect.ShipHit);
	}

	public void DebugSelfDestruct()
	{
		if (!IsDead)
			TakeDamage(Health, bypassShield: true);
	}
#endif

	/// <summary>Applies the automatic utility-point reward from a level-up.</summary>
	public void ApplyLevelUpUpgrade(float healthIncrease, float shieldIncrease, float damageIncrease)
	{
		float healthCap = Mathf.Max(1.0f, _startingMaxHealth * 2.0f);
		float shieldCap = Mathf.Max(0.0f, _startingMaxShield * 2.0f);
		float damageCap = Mathf.Max(0.0f, _startingBulletDamage * 4.0f);

		float appliedHealth = Mathf.Min(Mathf.Max(0.0f, healthIncrease), Mathf.Max(0.0f, healthCap - MaxHealth));
		MaxHealth += appliedHealth;
		Health = Mathf.Min(MaxHealth, Health + appliedHealth);

		float appliedShield = Mathf.Min(Mathf.Max(0.0f, shieldIncrease), Mathf.Max(0.0f, shieldCap - MaxShield));
		MaxShield += appliedShield;
		Shield = Mathf.Min(MaxShield, Shield + appliedShield);

		BulletDamage = Mathf.Min(damageCap, BulletDamage + Mathf.Max(0.0f, damageIncrease));
	}

	public override void _PhysicsProcess(double delta)
	{
		// Update heading before calculating thrust, so moving the mouse immediately
		// changes whether the same WASD input is forward, strafing, or reverse.
		Vector2 aimDirection = AimAtCursor();
		Vector2 input = GetMovementInput();
		float step = (float)delta;
		UpdateXpMagnetCoverage();
		HandleMagnetism(step);
		if (input == Vector2.Zero)
		{
			float coastDeceleration = MoveSpeed / Mathf.Max(0.1f, CoastStopSeconds);
			Velocity = Velocity.MoveToward(Vector2.Zero, coastDeceleration * step);
		}
		else
		{
			Vector2 shipForward = -GlobalTransform.Y;
			float alignment = Mathf.Clamp(shipForward.Dot(input), -1.0f, 1.0f);
			float speedMultiplier = GetHeadingSpeedMultiplier(alignment);
			Vector2 targetVelocity = input * MoveSpeed * speedMultiplier;
			bool changingDirection = Velocity.LengthSquared() > 0.01f && Velocity.Dot(targetVelocity) < 0.0f;
			float acceleration = MoveSpeed / Mathf.Max(0.1f, changingDirection ? DirectionChangeSeconds : 1.5f);
			Velocity = Velocity.MoveToward(targetVelocity, acceleration * step);
		}
		Vector2 velocityBeforeAsteroidContacts = Velocity;
		Vector2 positionBeforeAsteroidContacts = GlobalPosition;
		MoveAndSlide();
		HandleAsteroidContacts(velocityBeforeAsteroidContacts, positionBeforeAsteroidContacts, step);
		if (Input.IsMouseButtonPressed(MouseButton.Left) && _fireCooldown.TimeLeft <= 0.0)
			Fire(aimDirection);
	}

	private float GetHeadingSpeedMultiplier(float alignment)
	{
		float forward = Mathf.Max(0.0f, ForwardSpeedMultiplier);
		float strafe = Mathf.Clamp(StrafeSpeedMultiplier, 0.0f, forward);
		float reverse = Mathf.Clamp(ReverseSpeedMultiplier, 0.0f, strafe);
		return alignment >= 0.0f
			? Mathf.Lerp(strafe, forward, alignment)
			: Mathf.Lerp(reverse, strafe, alignment + 1.0f);
	}

	private void HandleAsteroidContacts(Vector2 velocityBeforeContact, Vector2 positionBeforeContact, float delta)
	{
		bool hitAsteroid = false;
		float strongestApproach = 0.0f;
		Vector2 incomingDirection = velocityBeforeContact.Normalized();
		for (int i = 0; i < GetSlideCollisionCount(); i++)
		{
			KinematicCollision2D collision = GetSlideCollision(i);
			Node? collider = collision.GetCollider() as Node;
			if (collider is BreakableEntityController asteroid)
			{
				hitAsteroid = true;
				float currentSpeed = velocityBeforeContact.Length();
				if (currentSpeed > 0.01f)
				{
					// A contact normal faces out of the asteroid toward the ship. Its
					// inverse is the direction of an incoming, head-on impact. A side
					// scrape has a near-zero alignment and should preserve ship speed.
					Vector2 intoAsteroid = -collision.GetNormal();
					if (intoAsteroid.LengthSquared() <= Mathf.Epsilon)
						intoAsteroid = GlobalPosition.DirectionTo(asteroid.GlobalPosition);
					strongestApproach = Mathf.Max(strongestApproach,
						Mathf.Max(0.0f, incomingDirection.Dot(intoAsteroid.Normalized())));
					asteroid.ApplyPush(GlobalPosition.DirectionTo(asteroid.GlobalPosition), currentSpeed);
				}
			}
			else if (collider is EnemyShipController enemyShip)
			{
				enemyShip.ResolvePlayerCollision(this);
			}
		}
		if (!hitAsteroid)
			return;

		// Keep real collision resolution, but do not accept an impulse that launches
		// the ship. Side contact retains 90% speed, smoothly increasing to the
		// intended 50% retention for a directly head-on collision.
		float glancingRetention = Mathf.Clamp(GlancingAsteroidSpeedRetention, 0.0f, 1.0f);
		float headOnRetention = Mathf.Clamp(HeadOnAsteroidSpeedRetention, 0.0f, glancingRetention);
		float speedRetention = Mathf.Lerp(glancingRetention, headOnRetention, strongestApproach);
		Velocity = velocityBeforeContact * speedRetention;
		float maxAllowedDisplacement = velocityBeforeContact.Length() * delta + 4.0f;
		Vector2 displacement = GlobalPosition - positionBeforeContact;
		if (displacement.Length() > maxAllowedDisplacement)
			GlobalPosition = positionBeforeContact + displacement.Normalized() * maxAllowedDisplacement;
	}

	private Vector2 GetMovementInput()
	{
		Vector2 movement = new(
			(Input.IsKeyPressed(Key.D) ? 1.0f : 0.0f) - (Input.IsKeyPressed(Key.A) ? 1.0f : 0.0f),
			(Input.IsKeyPressed(Key.S) ? 1.0f : 0.0f) - (Input.IsKeyPressed(Key.W) ? 1.0f : 0.0f));
		if (movement == Vector2.Zero)
			return movement;

		// Quantize the mouse direction to one of eight compass directions. When the
		// keyboard is pointed into that octant, blend toward it for more intentional
		// movement while retaining direct WASD control.
		Vector2 mouseOctant = GetMouseOctantDirection();
		if (movement.Dot(mouseOctant) > 0.0f)
			movement = movement.Lerp(mouseOctant, Mathf.Clamp(MouseMovementInfluence, 0.0f, 1.0f));
		return movement.LengthSquared() > 1.0f ? movement.Normalized() : movement;
	}

	private Vector2 GetMouseOctantDirection()
	{
		Vector2 aim = GlobalPosition.DirectionTo(GetGlobalMousePosition());
		if (aim.LengthSquared() <= Mathf.Epsilon)
			return Vector2.Right;
		float octantAngle = Mathf.Round(aim.Angle() / (Mathf.Pi / 4.0f)) * (Mathf.Pi / 4.0f);
		return Vector2.FromAngle(octantAngle);
	}

	/// <summary>Pulls repair pellets through two local rings and XP through its own camera-sized field.</summary>
	private void HandleMagnetism(float delta)
	{
		// Both drop types keep the established close/outer rings. The XP-only
		// camera field runs afterward as a fallback, so an XP pellet outside those
		// rings still cannot be abandoned at a camera edge.
		_attractedDrops.Clear();
		// Process the inner field first so its stronger pull wins in the overlap.
		AttractDropsInField(_highMagnetField, HighMagnetSpeed, delta, _attractedDrops);
		AttractDropsInField(_lowMagnetField, LowMagnetSpeed, delta, _attractedDrops);
		AttractDropsInField(_xpMagnetField, LowMagnetSpeed * 0.5f, delta, _attractedDrops, xpOnly: true);
	}

	private void AttractDropsInField(Area2D field, float speed, float delta, HashSet<IMagnetizableDrop> attractedDrops, bool xpOnly = false)
	{
		foreach (Area2D area in field.GetOverlappingAreas())
		{
			if (area is not IMagnetizableDrop drop
				|| (xpOnly && area is not XpDropController)
				|| !attractedDrops.Add(drop))
				continue;
			drop.PullToward(GlobalPosition, speed, delta);
		}
	}

	private void UpdateXpMagnetCoverage()
	{
		Camera2D? camera = GetViewport().GetCamera2D();
		Vector2 visibleWorldSize = GetViewportRect().Size * (camera?.Zoom ?? Vector2.One);
		// A circle using the viewport diagonal covers every visible corner, rather
		// than merely the center-to-edge distance. The camera-follow offset is
		// included so its intentional smoothing delay never leaves an XP pellet
		// outside the player's magnet field.
		float cameraOffset = camera == null ? 0.0f : GlobalPosition.DistanceTo(camera.GetScreenCenterPosition());
		_xpMagnetShape.Radius = visibleWorldSize.Length() * 0.5f + cameraOffset + 8.0f;
	}

	private Vector2 AimAtCursor()
	{
		Vector2 direction = GlobalPosition.DirectionTo(GetGlobalMousePosition());
		if (direction.LengthSquared() <= Mathf.Epsilon)
			return Vector2.Right;
		// The ship artwork faces upward; Godot's zero rotation points right.
		Rotation = direction.Angle() + Mathf.Pi / 2.0f;
		return direction.Normalized();
	}

	private void Fire(Vector2 direction)
	{
		//Debugging line
		if (BulletScene == null)
		{
			GD.Print($"Fire called. BulletScene is null: {BulletScene == null}");
			return;
		}

		//Debugging line
		//if (BulletScene != null)
		//{
		//	GD.Print($"Bullet scene path: {BulletScene.ResourcePath}");
		//	
		//}
		//else
		//{
		//	GD.PrintErr("BulletScene was not assigned.");
		//	return;
		//}

		Area2D bullet = BulletScene.Instantiate<Area2D>();
		if (bullet is BulletController controller)
		{
			controller.Initialize(direction, BulletSpeed, this, BulletDamage);
		}
		bullet.GlobalPosition = _muzzle.GlobalPosition;
		Node parent = GetTree().CurrentScene ?? GetParent();
		parent.AddChild(bullet);
		SoundEffectsController.PlayOneShot(this, SoundEffectsController.Effect.MainGun);
		_fireCooldown.Start();
	}
}
