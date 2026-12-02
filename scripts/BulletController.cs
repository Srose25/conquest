#nullable enable
using Godot;

/// <summary>Moves a player bullet, reports its first target hit, and despawns it.</summary>
public partial class BulletController : Area2D
{
	[Signal] public delegate void HitEventHandler(Node target);
	[Export] public float LifetimeSeconds { get; set; } = 1.15f;

	private Vector2 _direction = Vector2.Right;
	private float _speed;
	private float _remainingLifetime;
	private Node? _source;
	private bool _hasHit;
	private float _damage = 1.0f;
	public Vector2 Direction => _direction;

	public override void _Ready()
	{
		CollisionLayer = 1 << 3;
		CollisionMask = (1 << 1) | (1 << 2);
		AddToGroup("player_bullet");
		_remainingLifetime = LifetimeSeconds;
		BodyEntered += OnBodyEntered;
		AreaEntered += OnAreaEntered;
		GetNode<VisibleOnScreenNotifier2D>("VisibleOnScreenNotifier2D").ScreenExited += OnScreenExited;
		QueueRedraw();
	}

	public void Initialize(Vector2 direction, float speed, Node? source = null, float damage = 1.0f)
	{
		_direction = direction.LengthSquared() > Mathf.Epsilon ? direction.Normalized() : Vector2.Right;
		_speed = Mathf.Max(0.0f, speed);
		_source = source;
		_damage = Mathf.Max(0.0f, damage);
		Rotation = _direction.Angle();
	}

	public override void _PhysicsProcess(double delta)
	{
		if (_speed <= 0.0f)
			return;
		GlobalPosition += _direction * _speed * (float)delta;
		_remainingLifetime -= (float)delta;
		if (_remainingLifetime <= 0.0f)
			QueueFree();
	}

	public override void _Draw()
	{
		DrawRect(new Rect2(-7.0f, -2.0f, 14.0f, 4.0f), new Color("006f88"));
		DrawRect(new Rect2(-6.0f, -1.0f, 12.0f, 2.0f), new Color("48ffff"));
	}

	private void OnBodyEntered(Node body)
	{
		HandleHit(body);
	}

	private void OnAreaEntered(Area2D area)
	{
		// Boss-thrown asteroids are intentionally non-solid hazards so they do
		// not launch the player. Handle their Area2D collision exactly like an
		// ordinary breakable asteroid hit by this bolt. Pickups and unrelated
		// trigger areas must never consume a player bolt.
		if (area is BossThrownAsteroidController)
			HandleHit(area);
	}

	private void HandleHit(Node body)
	{
		if (_hasHit || body == _source || !IsInstanceValid(body))
			return;
		_hasHit = true;
		BulletImpactController.Spawn(this, GlobalPosition);
		if (body is IDamageable damageable)
			damageable.TakeDamage(_damage, this);
		else if (body.GetParent() is IDamageable parentDamageable)
			parentDamageable.TakeDamage(_damage, this);
		PlayImpactSound(body);
		EmitSignal(SignalName.Hit, body);
		QueueFree();
	}

	private void PlayImpactSound(Node body)
	{
		Node target = body is IDamageable ? body : body.GetParent() ?? body;
		if (target is BreakableEntityController || target is BossThrownAsteroidController)
			SoundEffectsController.PlayOneShot(this, SoundEffectsController.Effect.AsteroidHit);
		else if (target is ActiveEnemyController)
			SoundEffectsController.PlayOneShot(this, SoundEffectsController.Effect.AsteroidHit, -100.0f);
		else if (target is EnemyShipController || target is WatcherBossController)
			SoundEffectsController.PlayOneShot(this, SoundEffectsController.Effect.ShipHit, -50.0f);
	}

	private void OnScreenExited()
	{
		if (!_hasHit)
			QueueFree();
	}
}
