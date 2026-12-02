#nullable enable
using Godot;

/// <summary>
/// Collectible experience pickup. One scene supports all denominations so the
/// drop spawner can compose an award into collectible denominations.
/// </summary>
public partial class XpDropController : Area2D, IMagnetizableDrop
{
	[Signal] public delegate void CollectedEventHandler(int amount);
	[Export] public int Amount { get; set; } = 1;

	private Vector2 _burstDirection;
	private float _burstTravelDistance;
	private float _burstElapsed;
	private const float BurstDurationSeconds = 5.0f;

	public override void _Ready()
	{
		// Layer 6 keeps the normal nearby magnet rings working; layer 7 is the
		// player's dedicated camera-wide XP magnet field. Neither belongs to any
		// projectile collision mask.
		CollisionLayer = (1u << 5) | (1u << 6);
		CollisionMask = 1;
		BodyEntered += OnBodyEntered;
		GetNode<Sprite2D>("Sprite2D").Texture = GetTextureForAmount(Amount);
	}

	public void InitializeBurst(Vector2 direction, float travelDistance)
	{
		_burstDirection = direction.LengthSquared() > Mathf.Epsilon ? direction.Normalized() : Vector2.Right;
		_burstTravelDistance = Mathf.Max(0.0f, travelDistance);
		_burstElapsed = 0.0f;
	}

	/// <summary>
	/// Spawns an XP award. Ordinary enemies deliberately split large rewards into
	/// 9/5/2/1 pellets; bosses use the XP_Pellet_15 sprite as a 15-to-50 XP
	/// denomination so large rewards do not flood the arena with pickups.
	/// </summary>
	public static void Spawn(
		Node source,
		Vector2 position,
		int amount,
		bool allowLargePellet = false,
		float largePelletChance = 0.30f,
		Vector2? burstContainmentCenter = null,
		float burstContainmentRadius = 0.0f)
	{
		if (amount <= 0)
			return;
		PackedScene? scene = GD.Load<PackedScene>("res://scenes/resources/XpDrop.tscn");
		Node? container = source.GetTree().CurrentScene?.GetNodeOrNull("World/ResourceDrops");
		Node? parent = container ?? source.GetParent() ?? source.GetTree().CurrentScene;
		if (scene == null || parent == null)
			return;

		RandomNumberGenerator random = new();
		random.Randomize();
		float hitboxRadius = GetSourceHitboxRadius(source);
		int remaining = amount;
		int[] denominations = new[] { 9, 5, 2, 1 };
		while (remaining > 0)
		{
			int denomination = ChooseDenomination(
				remaining,
				denominations,
				random,
				allowLargePellet,
				largePelletChance);
			remaining -= denomination;
			XpDropController drop = scene.Instantiate<XpDropController>();
			drop.Amount = denomination;
			Vector2 direction = Vector2.FromAngle(random.RandfRange(0.0f, Mathf.Tau));
			float maxTravel = hitboxRadius * 1.20f;
			if (burstContainmentCenter.HasValue && burstContainmentRadius > 0.0f)
			{
				// Boss XP is allowed to burst all the way to the edge of the player's
				// dedicated XP field, but never past it. Account for the direction of
				// every pellet because the Watcher need not die at the field's center.
				maxTravel = GetContainedBurstDistance(
					position,
					direction,
					burstContainmentCenter.Value,
					burstContainmentRadius);
			}
			float finalDistance = Mathf.Sqrt(random.Randf()) * Mathf.Max(0.0f, maxTravel);
			float initialDistance = Mathf.Min(
				Mathf.Sqrt(random.Randf()) * hitboxRadius * 0.45f,
				finalDistance);
			Vector2 dropPosition = position + direction * initialDistance;
			drop.InitializeBurst(direction, Mathf.Max(0.0f, finalDistance - initialDistance));
			if (parent is Node2D parent2D)
				drop.Position = parent2D.ToLocal(dropPosition);
			else
				drop.GlobalPosition = dropPosition;
			parent.CallDeferred(Node.MethodName.AddChild, drop);
		}
	}

	private static float GetContainedBurstDistance(Vector2 origin, Vector2 direction, Vector2 center, float radius)
	{
		// Keep the complete pellet sprite inside the field rather than only its
		// center, preventing a visual edge case where a last pellet cannot enter
		// the XP magnet's collision circle.
		float safeRadius = Mathf.Max(0.0f, radius - 10.0f);
		Vector2 offset = origin - center;
		if (safeRadius <= 0.0f || offset.LengthSquared() > safeRadius * safeRadius)
			return 0.0f;
		float projection = offset.Dot(direction);
		float discriminant = projection * projection + safeRadius * safeRadius - offset.LengthSquared();
		return Mathf.Max(0.0f, -projection + Mathf.Sqrt(Mathf.Max(0.0f, discriminant)));
	}

	private static int ChooseDenomination(
		int remaining,
		int[] denominations,
		RandomNumberGenerator random,
		bool allowLargePellet,
		float largePelletChance)
	{
		if (allowLargePellet
			&& remaining >= 15
			&& random.Randf() < Mathf.Clamp(largePelletChance, 0.0f, 1.0f))
			return random.RandiRange(15, Mathf.Min(50, remaining));

		// Randomizing among valid smaller values makes an ordinary award feel like a
		// compact burst of pickups: for example 5+5+5 or 9+5+1, not a fixed recipe.
		Godot.Collections.Array<int> valid = new();
		foreach (int denomination in denominations)
		{
			if (denomination <= remaining)
				valid.Add(denomination);
		}
		return valid[random.RandiRange(0, valid.Count - 1)];
	}

	public void PullToward(Vector2 target, float speed, float delta)
	{
		GlobalPosition = GlobalPosition.MoveToward(target, Mathf.Max(0.0f, speed) * delta);
	}

	public override void _Process(double delta)
	{
		if (_burstElapsed >= BurstDurationSeconds || _burstTravelDistance <= 0.0f)
			return;
		float previousProgress = _burstElapsed / BurstDurationSeconds;
		_burstElapsed = Mathf.Min(BurstDurationSeconds, _burstElapsed + (float)delta);
		float currentProgress = _burstElapsed / BurstDurationSeconds;
		float previousDistance = _burstTravelDistance * (2.0f * previousProgress - previousProgress * previousProgress);
		float currentDistance = _burstTravelDistance * (2.0f * currentProgress - currentProgress * currentProgress);
		GlobalPosition += _burstDirection * (currentDistance - previousDistance);
	}

	private void OnBodyEntered(Node body)
	{
		if (body is not PlayerController player)
			return;
		ProgressionManager? progression = GetTree().CurrentScene?.GetNodeOrNull<ProgressionManager>("ProgressionManager");
		if (progression != null)
		{
			progression.AddExperience(Amount);
			// Play only once the XP has actually been applied, which is the same
			// event that updates the XP bar rather than the earlier magnet pull.
			SoundEffectsController.PlayOneShotWithRandomPitch(
				this,
				SoundEffectsController.Effect.XpCollect,
				-50.0f,
				50.0f);
		}
		EmitSignal(SignalName.Collected, Amount);
		QueueFree();
	}

	private static Texture2D? GetTextureForAmount(int amount)
	{
		int denomination = amount switch
		{
			>= 15 => 15,
			>= 9 => 9,
			>= 5 => 5,
			>= 2 => 2,
			_ => 1
		};
		return GD.Load<Texture2D>($"res://Sprites/XP_Pellet_{denomination}.png");
	}

	private static float GetSourceHitboxRadius(Node source)
	{
		CollisionShape2D? collision = source.GetNodeOrNull<CollisionShape2D>("CollisionShape2D");
		return collision?.Shape is CircleShape2D circle ? circle.Radius : 12.0f;
	}
}
