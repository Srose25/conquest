#nullable enable
using Godot;

/// <summary>
/// A Watcher-summoned meteor. It is an Area2D instead of a rigid asteroid so
/// it can strike at bolt speed without shoving the player across the map.
/// Player bullets may destroy it, but it never awards XP.
/// </summary>
public partial class BossThrownAsteroidController : Area2D, IDamageable
{
	[Export] public int MinHitsToDestroy { get; set; } = 2;
	[Export] public int MaxHitsToDestroy { get; set; } = 3;
	[Export] public float ImpactDamage { get; set; } = 2.0f;
	[Export] public float LifetimeSeconds { get; set; } = 5.0f;
	[Export(PropertyHint.Range, "0,1,0.05")] public float LowHealthRepairDropChance { get; set; } = 0.50f;

	private readonly RandomNumberGenerator _random = new();
	private float _health;
	private float _remainingLifetime;
	private float _launchDelay;
	private float _summonFadeDuration;
	private float _speed;
	private Vector2 _direction = Vector2.Right;
	private Node2D? _homingTarget;
	private Vector2 _avoidanceCenter;
	private float _avoidanceRadius;
	private bool _summonComplete;
	private bool _launchRequested;
	private bool _launched;
	private bool _resolved;
	private ShaderMaterial? _hitFlashMaterial;
	private float _hitFlashSeconds;
	private const float HitFlashDuration = 0.12f;

	public override void _Ready()
	{
		CollisionLayer = 1 << 1;
		// Player, hostile ships/trackers, and player bullets. A summoned meteor is
		// dangerous to anything that wanders into the Watcher's arena, not only
		// the player it was originally thrown toward.
		CollisionMask = (1 << 0) | (1 << 2) | (1 << 3);
		Monitorable = true;
		AddToGroup("boss_thrown_meteor");
		_random.Randomize();
		int minimum = Mathf.Max(1, MinHitsToDestroy);
		_health = _random.RandiRange(minimum, Mathf.Max(minimum, MaxHitsToDestroy));
		_remainingLifetime = Mathf.Max(0.1f, LifetimeSeconds);
		BodyEntered += OnBodyEntered;
		Sprite2D sprite = GetNode<Sprite2D>("Sprite2D");
		if (sprite.Material is ShaderMaterial material)
		{
			_hitFlashMaterial = (ShaderMaterial)material.Duplicate();
			sprite.Material = _hitFlashMaterial;
			_hitFlashMaterial.SetShaderParameter("flash_amount", 0.0f);
		}
		// The Watcher owns the SummonAsteroid cue. Keep the meteor invisible until
		// its explicit summon phase begins, even if the scene is instantiated a
		// frame before Initialize is called.
		sprite.Modulate = new Color(1.0f, 1.0f, 1.0f, 0.0f);
	}

	public void Initialize(Vector2 direction, float speed, float launchDelaySeconds, bool launchWhenSummoned = true)
	{
		_direction = direction.LengthSquared() > Mathf.Epsilon ? direction.Normalized() : Vector2.Right;
		_speed = Mathf.Max(0.0f, speed);
		_launchDelay = Mathf.Max(0.0f, launchDelaySeconds);
		_summonFadeDuration = _launchDelay;
		Rotation = _direction.Angle();
		_summonComplete = _launchDelay <= 0.0f;
		_launchRequested = launchWhenSummoned;
		_launched = false;
		GetNode<Sprite2D>("Sprite2D").Modulate = new Color(1.0f, 1.0f, 1.0f, _launched ? 1.0f : 0.0f);
		if (_summonComplete)
		{
			GetNode<Sprite2D>("Sprite2D").Modulate = Colors.White;
			BeginLaunchIfRequested();
		}
	}

	/// <summary>Used by the radial formation once every summoned meteor is visible.</summary>
	public void TriggerLaunch()
	{
		if (_resolved)
			return;
		_launchRequested = true;
		BeginLaunchIfRequested();
	}

	/// <summary>
	/// Targeted meteors can be summoned anywhere around the Watcher. If their
	/// straight route to the player crosses its visual body, they bend around the
	/// boss instead of visually cutting through it.
	/// </summary>
	public void ConfigureHoming(Node2D target, Vector2 avoidanceCenter, float avoidanceRadius)
	{
		_homingTarget = target;
		_avoidanceCenter = avoidanceCenter;
		_avoidanceRadius = Mathf.Max(0.0f, avoidanceRadius);
	}

	public override void _PhysicsProcess(double delta)
	{
		if (_resolved)
			return;
		float step = (float)delta;
		_remainingLifetime -= step;
		if (_remainingLifetime <= 0.0f)
		{
			QueueFree();
			return;
		}
		if (!_summonComplete)
		{
			_launchDelay -= step;
			float fadeProgress = _summonFadeDuration <= 0.0f
				? 1.0f
				: Mathf.Clamp(1.0f - _launchDelay / _summonFadeDuration, 0.0f, 1.0f);
			GetNode<Sprite2D>("Sprite2D").Modulate = new Color(1.0f, 1.0f, 1.0f, fadeProgress);
			if (_launchDelay <= 0.0f)
			{
				_summonComplete = true;
				GetNode<Sprite2D>("Sprite2D").Modulate = Colors.White;
				BeginLaunchIfRequested();
			}
			return;
		}
		if (!_launched)
			return;
		UpdateHomingGuidance(step);
		GlobalPosition += _direction * _speed * step;
		Rotation = _direction.Angle();
	}

	private void UpdateHomingGuidance(float delta)
	{
		if (!IsInstanceValid(_homingTarget) || _speed <= 0.0f)
			return;
		Vector2 toTarget = GlobalPosition.DirectionTo(_homingTarget!.GlobalPosition);
		if (toTarget.LengthSquared() <= Mathf.Epsilon)
			return;
		Vector2 desiredDirection = toTarget;
		if (_avoidanceRadius > 0.0f && PathCrossesWatcher(GlobalPosition, _homingTarget.GlobalPosition))
		{
			Vector2 radial = _avoidanceCenter.DirectionTo(GlobalPosition);
			if (radial.LengthSquared() <= Mathf.Epsilon)
				radial = toTarget.Rotated(Mathf.Pi * 0.5f);
			float turnSign = radial.Cross(toTarget);
			if (Mathf.Abs(turnSign) < 0.01f)
				turnSign = 1.0f;
			Vector2 tangent = radial.Rotated(turnSign >= 0.0f ? -Mathf.Pi * 0.5f : Mathf.Pi * 0.5f);
			desiredDirection = toTarget.Lerp(tangent, 0.85f).Normalized();
		}
		float turnBlend = Mathf.Clamp(9.0f * delta, 0.0f, 1.0f);
		_direction = _direction.Lerp(desiredDirection, turnBlend).Normalized();

		// Keep the actual visual/collision circles apart even on a sharp approach.
		Vector2 nextPosition = GlobalPosition + _direction * _speed * delta;
		Vector2 fromCenter = _avoidanceCenter.DirectionTo(nextPosition);
		if (_avoidanceRadius > 0.0f && nextPosition.DistanceTo(_avoidanceCenter) < _avoidanceRadius)
		{
			if (fromCenter.LengthSquared() <= Mathf.Epsilon)
				fromCenter = _direction.Rotated(Mathf.Pi * 0.5f);
			GlobalPosition = _avoidanceCenter + fromCenter.Normalized() * _avoidanceRadius;
			_direction = fromCenter.Rotated(Mathf.Pi * 0.5f);
		}
	}

	private bool PathCrossesWatcher(Vector2 from, Vector2 to)
	{
		Vector2 segment = to - from;
		float lengthSquared = segment.LengthSquared();
		if (lengthSquared <= Mathf.Epsilon)
			return from.DistanceTo(_avoidanceCenter) < _avoidanceRadius;
		float t = Mathf.Clamp((_avoidanceCenter - from).Dot(segment) / lengthSquared, 0.0f, 1.0f);
		Vector2 closest = from + segment * t;
		return closest.DistanceTo(_avoidanceCenter) < _avoidanceRadius;
	}

	private void BeginLaunchIfRequested()
	{
		if (_launched || !_summonComplete || !_launchRequested)
			return;
		_launched = true;
		SoundEffectsController.PlayOneShot(this, SoundEffectsController.Effect.ThrowAsteroid);
	}

	public override void _Process(double delta)
	{
		if (_hitFlashSeconds <= 0.0f || _hitFlashMaterial == null)
			return;
		_hitFlashSeconds = Mathf.Max(0.0f, _hitFlashSeconds - (float)delta);
		_hitFlashMaterial.SetShaderParameter("flash_amount", _hitFlashSeconds / HitFlashDuration);
	}

	public void TakeDamage(float amount, Node? source = null)
	{
		if (_resolved || amount <= 0.0f)
			return;
		_health = Mathf.Max(0.0f, _health - amount);
		FlashHit();
		if (_health <= 0.0f)
			DestroyByPlayer();
	}

	private void OnBodyEntered(Node body)
	{
		if (_resolved || !_launched)
			return;
		if (body is PlayerController player)
		{
			if (player.IsDead)
				return;
			_resolved = true;
			// This is a direct hull impact: two damage, explicitly bypassing shields.
			player.TakeDamage(ImpactDamage, bypassShield: true);
			SoundEffectsController.PlayOneShot(this, SoundEffectsController.Effect.ShipHit);
			QueueFree();
			return;
		}
		if (body is EnemyShipController enemyShip)
		{
			_resolved = true;
			enemyShip.TakeDamage(ImpactDamage, this, damageShield: true);
			QueueFree();
			return;
		}
		if (body is ActiveEnemyController tracker)
		{
			_resolved = true;
			tracker.TakeDamage(ImpactDamage, this);
			QueueFree();
		}
	}

	private void DestroyByPlayer()
	{
		if (_resolved)
			return;
		_resolved = true;
		SoundEffectsController.PlayOneShot(this, SoundEffectsController.Effect.AsteroidExplode);
		BreakEffectController.Spawn(this, GlobalPosition, _random.RandiRange(3, 5));
		PlayerController? player = GetTree().GetFirstNodeInGroup("player") as PlayerController;
		if (player != null && !player.IsDead && player.Health <= 6.0f && _random.Randf() <= LowHealthRepairDropChance)
			ResourceDropController.Spawn(this, GlobalPosition, 1);
		QueueFree();
	}

	private void FlashHit()
	{
		if (_hitFlashMaterial == null)
			return;
		_hitFlashSeconds = HitFlashDuration;
		_hitFlashMaterial.SetShaderParameter("flash_color", Colors.White);
		_hitFlashMaterial.SetShaderParameter("flash_amount", 1.0f);
	}
}
