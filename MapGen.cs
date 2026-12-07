#nullable enable
using Godot;
using System.Collections.Generic;

/// <summary>Continuously generates reusable entity scenes in chunks around the player.</summary>
public partial class MapGen : Node2D
{
	[Export] public PackedScene? PassiveEntityScene { get; set; }
	[Export] public PackedScene? ActiveEnemyScene { get; set; }
	[Export] public PackedScene? EnemyShipScene { get; set; }
	[Export] public PackedScene? WatcherBossScene { get; set; }
	[Export] public Vector2 ChunkSize { get; set; } = Vector2.Zero;
	[Export] public int GenerationRadius { get; set; } = 2;
	[Export] public int PassiveEntitiesPerChunk { get; set; } = 5;
	[Export] public int ActiveEnemiesMinPerChunk { get; set; } = 1;
	[Export] public int ActiveEnemiesMaxPerChunk { get; set; } = 5;
	[Export] public int TrackerUnlockLevel { get; set; } = 2;
	[Export(PropertyHint.Range, "0,1,0.05")] public float EnemyShipSpawnChance { get; set; } = 0.4f;
	[Export] public int EnemyShipsMinPerChunk { get; set; } = 1;
	[Export] public int EnemyShipsMaxPerChunk { get; set; } = 2;
	// A readable encounter is two ships maximum. Other generated ships keep
	// patrolling until an active pursuer disengages and frees a lock slot.
	[Export(PropertyHint.Range, "1,6,1")] public int MaxEnemyShipsFollowingPlayer { get; set; } = 2;
	[Export] public int EnemyShipUnlockLevel { get; set; } = 3;
	[Export] public int WatcherUnlockLevel { get; set; } = 5;
	[Export(PropertyHint.Range, "0,1,0.01")] public float WatcherSpawnChance { get; set; } = 0.04f;
	// The arena itself is exactly one viewport-sized oval. Hostile spawns get a
	// small additional buffer so they cannot appear on its rim or immediately
	// drift in from a freshly generated adjacent chunk.
	[Export] public float WatcherHostileExclusionPadding { get; set; } = 96.0f;
	[Export] public float ReferenceChunkSize { get; set; } = 480.0f;
	[Export] public float PassiveDensityMultiplier { get; set; } = 1.25f;
	[Export] public float PlayerClearanceRadius { get; set; } = 180.0f;
	[Export] public float ActiveEnemySpawnClearanceRadius { get; set; } = 700.0f;
	[Export(PropertyHint.Range, "0,1,0.05")] public float SafeChunkChance { get; set; } = 0.3f;

	private readonly HashSet<Vector2I> _generatedChunks = new();
	private readonly HashSet<Vector2I> _queuedChunks = new();
	private readonly Queue<ChunkRequest> _pendingChunks = new();
	private readonly HashSet<Vector2I> _queuedEnemyShipChunks = new();
	private readonly Queue<EnemyShipSpawnRequest> _pendingEnemyShipSpawns = new();
	private readonly Dictionary<Vector2I, int> _chunkVisitCounts = new();
	private readonly Dictionary<Vector2I, int> _enemyShipSpawnAttempts = new();
	private readonly HashSet<Vector2I> _watcherSpawnRolledChunks = new();
	private readonly Dictionary<Vector2I, int> _watcherSpawnAttempts = new();
	private readonly List<WatcherArena> _watcherArenas = new();
	private readonly RandomNumberGenerator _random = new();
	private Node2D _passiveEntities = null!;
	private Node2D _activeEntities = null!;
	private Node2D? _player;
	private ProgressionManager? _progression;
	private bool _trackersUnlocked;
	private bool _enemyShipsUnlocked;
	private Label? _enemyWarningLabel;
	private bool _hasShownFirstEnemyWarning;
	private bool _watchersUnlocked;
	private WatcherBossController? _engagedWatcher;
	private Vector2I _lastPlayerChunk = new(int.MinValue, int.MinValue);
	private Vector2I _lastGridCell = new(int.MinValue, int.MinValue);

	private readonly struct ChunkRequest
	{
		public readonly Vector2I Coordinate;
		public readonly bool IsInitialGeneration;

		public ChunkRequest(Vector2I coordinate, bool isInitialGeneration)
		{
			Coordinate = coordinate;
			IsInitialGeneration = isInitialGeneration;
		}
	}

	private readonly struct EnemyShipSpawnRequest
	{
		public readonly Vector2I Coordinate;
		public readonly bool IsInitialGeneration;

		public EnemyShipSpawnRequest(Vector2I coordinate, bool isInitialGeneration)
		{
			Coordinate = coordinate;
			IsInitialGeneration = isInitialGeneration;
		}
	}

	private readonly struct WatcherArena
	{
		public readonly Vector2 Center;
		public readonly Vector2 Radius;

		public WatcherArena(Vector2 center, Vector2 radius)
		{
			Center = center;
			Radius = radius;
		}
	}

	public override void _Ready()
	{
		AddToGroup("map_generator");
		_random.Randomize();
		// A chunk is one complete viewport resolution, not an arbitrary fixed square.
		ChunkSize = GetViewportRect().Size;
		PassiveEntityScene ??= GD.Load<PackedScene>("res://scenes/actors/PassiveEntity.tscn");
		ActiveEnemyScene ??= GD.Load<PackedScene>("res://scenes/actors/ActiveEnemy.tscn");
		EnemyShipScene ??= GD.Load<PackedScene>("res://scenes/actors/EnemyShip.tscn");
		WatcherBossScene ??= GD.Load<PackedScene>("res://scenes/actors/Watcher.tscn");
		_passiveEntities = GetNode<Node2D>("PassiveEntities");
		_activeEntities = GetNode<Node2D>("ActiveEntities");

	}

	public override void _Process(double delta)
	{
		_player ??= GetTree().GetFirstNodeInGroup("player") as Node2D;
		if (!IsInstanceValid(_player))
			return;

		Vector2I playerChunk = GetChunk(_player!.GlobalPosition);
		bool hostileAvailabilityChanged = UpdateHostileAvailability(playerChunk);
		bool playerChangedChunk = playerChunk != _lastPlayerChunk;
		if (playerChangedChunk)
		{
			bool firstChunkEntry = _lastPlayerChunk.X == int.MinValue;
			if (firstChunkEntry)
				QueueInitialChunkWindow(playerChunk);
			else
				QueueEnteredChunkEdges(_lastPlayerChunk, playerChunk);
			if (firstChunkEntry)
				SpawnTrackersForInitialOuterChunks(playerChunk);
			else
				SpawnHostilesForChunksLeavingProtectionBox(_lastPlayerChunk, playerChunk);
			_lastPlayerChunk = playerChunk;
		}
		// Spread ship scene creation over successive frames. In particular, level
		// unlocks can make the whole outer ring eligible at once; instantiating all
		// of those ships synchronously was the hitch felt when a ship "loaded".
		ProcessEnemyShipSpawnQueue(playerChunk);
		bool generatedChunk = ProcessGenerationQueue(playerChunk);
		// These routines walk every generated entity. They only need to run when
		// the 5x5 window actually changes or a queued chunk has just entered it;
		// doing so every rendered frame was repeatedly scanning hundreds of idle
		// asteroids while the player remained inside one chunk.
		if (playerChangedChunk || generatedChunk || hostileAvailabilityChanged)
		{
			UpdatePhysicsWindow(playerChunk);
			RemoveTrackersOutsideActiveRadius(playerChunk);
			RemovePassiveAsteroidsOutsideActiveRadius(playerChunk);
		}
		// The grid is aligned to 64-unit cells. Camera movement inside the same
		// cell does not change any visible line positions, so rebuilding ~112 lines
		// every rendered frame is unnecessary. Queue a redraw only when the grid
		// needs a new cell range.
		Camera2D? camera = GetViewport().GetCamera2D();
		Vector2 gridCenter = camera?.GlobalPosition ?? _player.GlobalPosition;
		Vector2I gridCell = new(Mathf.FloorToInt(gridCenter.X / 64.0f), Mathf.FloorToInt(gridCenter.Y / 64.0f));
		if (gridCell != _lastGridCell)
		{
			_lastGridCell = gridCell;
			QueueRedraw();
		}
	}

	private bool UpdateHostileAvailability(Vector2I playerChunk)
	{
		_progression ??= GetTree().GetFirstNodeInGroup("progression_manager") as ProgressionManager;
		_progression ??= GetTree().CurrentScene?.GetNodeOrNull<ProgressionManager>("ProgressionManager");
		if (_progression == null)
			return false;
		bool availabilityChanged = false;

		// A run can level up without crossing a chunk boundary. Unlocking either
		// hostile type populates only the outer ring, preserving the nearby 3x3
		// protection box.
		if (!_trackersUnlocked && _progression.Level >= Mathf.Max(1, TrackerUnlockLevel))
		{
			_trackersUnlocked = true;
			availabilityChanged = true;
			// Some chunks were already generated while trackers were locked. Roll
			// those eligible chunks immediately so level 2 always activates tracker
			// spawning without waiting for the player to leave them behind.
			SpawnTrackersForEligibleActiveChunks(playerChunk, "unlock");
		}
		if (!_enemyShipsUnlocked && _progression.Level >= Mathf.Max(1, EnemyShipUnlockLevel))
		{
			_enemyShipsUnlocked = true;
			availabilityChanged = true;
			SpawnEnemyShipsForOuterRing(playerChunk);
		}
		if (!_watchersUnlocked && _progression.Level >= Mathf.Max(1, WatcherUnlockLevel))
		{
			_watchersUnlocked = true;
			availabilityChanged = true;
			SpawnWatchersForEligibleActiveChunks(playerChunk);
		}
		return availabilityChanged;
	}

	public override void _Draw()
	{
		Camera2D? camera = GetViewport().GetCamera2D();
		Vector2 center = camera?.GlobalPosition ?? _player?.GlobalPosition ?? Vector2.Zero;
		const float drawRange = 1800.0f;
		float firstX = Mathf.Floor(center.X / 64.0f) * 64.0f - drawRange;
		float firstY = Mathf.Floor(center.Y / 64.0f) * 64.0f - drawRange;
		Color gridColor = new(56.0f / 255.0f, 217.0f / 255.0f, 255.0f / 255.0f, 0.25f);
		for (float x = firstX; x <= center.X + drawRange; x += 64.0f)
			DrawLine(new Vector2(x, center.Y - drawRange), new Vector2(x, center.Y + drawRange), gridColor, 1.5f, true);
		for (float y = firstY; y <= center.Y + drawRange; y += 64.0f)
			DrawLine(new Vector2(center.X - drawRange, y), new Vector2(center.X + drawRange, y), gridColor, 1.5f, true);
	}

	private void QueueInitialChunkWindow(Vector2I playerChunk)
	{
		int radius = Mathf.Max(0, GenerationRadius);
		for (int y = -radius; y <= radius; y++)
		{
			for (int x = -radius; x <= radius; x++)
				QueueChunk(new Vector2I(playerChunk.X + x, playerChunk.Y + y), true);
		}
	}

	private void QueueEnteredChunkEdges(Vector2I previousChunk, Vector2I currentChunk)
	{
		int radius = Mathf.Max(0, GenerationRadius);
		int deltaX = currentChunk.X - previousChunk.X;
		int deltaY = currentChunk.Y - previousChunk.Y;
		if (Mathf.Abs(deltaX) > 1 || Mathf.Abs(deltaY) > 1)
		{
			QueueInitialChunkWindow(currentChunk);
			return;
		}

		if (deltaX != 0)
		{
			int edgeX = currentChunk.X + Mathf.Sign(deltaX) * radius;
			for (int y = -radius; y <= radius; y++)
				QueueChunk(new Vector2I(edgeX, currentChunk.Y + y), false);
		}
		if (deltaY != 0)
		{
			int edgeY = currentChunk.Y + Mathf.Sign(deltaY) * radius;
			for (int x = -radius; x <= radius; x++)
				QueueChunk(new Vector2I(currentChunk.X + x, edgeY), false);
		}
	}

	private void QueueChunk(Vector2I chunk, bool isInitialGeneration)
	{
		if (_generatedChunks.Contains(chunk) || !_queuedChunks.Add(chunk))
			return;
		_pendingChunks.Enqueue(new ChunkRequest(chunk, isInitialGeneration));
	}

	private bool ProcessGenerationQueue(Vector2I playerChunk)
	{
		int radius = Mathf.Max(0, GenerationRadius);
		while (_pendingChunks.Count > 0)
		{
			ChunkRequest request = _pendingChunks.Dequeue();
			_queuedChunks.Remove(request.Coordinate);
			if (Mathf.Abs(request.Coordinate.X - playerChunk.X) > radius || Mathf.Abs(request.Coordinate.Y - playerChunk.Y) > radius)
				continue;
			GenerateChunk(request.Coordinate, request.IsInitialGeneration);
			return true;
		}
		return false;
	}

	private bool ProcessEnemyShipSpawnQueue(Vector2I playerChunk)
	{
		int radius = Mathf.Max(0, GenerationRadius);
		while (_pendingEnemyShipSpawns.Count > 0)
		{
			EnemyShipSpawnRequest request = _pendingEnemyShipSpawns.Dequeue();
			_queuedEnemyShipChunks.Remove(request.Coordinate);
			if (GetChunkDistance(request.Coordinate, playerChunk) > radius)
				continue;
			SpawnEnemyShipsForChunkNow(request.Coordinate, request.IsInitialGeneration);
			return true;
		}
		return false;
	}

	private void SpawnTrackersForChunkVisit(Vector2I chunk)
	{
		if (!_trackersUnlocked)
			return;
		int visitNumber = _chunkVisitCounts.GetValueOrDefault(chunk) + 1;
		_chunkVisitCounts[chunk] = visitNumber;
		SpawnTrackersForChunk(chunk, visitNumber, $"visit{visitNumber}");
	}

	private void SpawnTrackersForInitialOuterChunks(Vector2I centerChunk)
	{
		if (!_trackersUnlocked)
			return;
		int radius = Mathf.Max(0, GenerationRadius);
		for (int y = -radius; y <= radius; y++)
		{
			for (int x = -radius; x <= radius; x++)
			{
				if (Mathf.Abs(x) <= 1 && Mathf.Abs(y) <= 1)
					continue;
				Vector2I chunk = new(centerChunk.X + x, centerChunk.Y + y);
				SpawnTrackersForChunk(chunk, 0, "initial");
			}
		}
	}

	private void SpawnTrackersForEligibleActiveChunks(Vector2I playerChunk, string nameSuffix)
	{
		if (!_trackersUnlocked)
			return;
		int radius = Mathf.Max(0, GenerationRadius);
		foreach (Vector2I chunk in _generatedChunks)
		{
			int distance = GetChunkDistance(chunk, playerChunk);
			if (distance > 1 && distance <= radius)
				SpawnTrackersForChunk(chunk, _chunkVisitCounts.GetValueOrDefault(chunk), nameSuffix);
		}
	}

	private void SpawnHostilesForChunksLeavingProtectionBox(Vector2I previousPlayerChunk, Vector2I currentPlayerChunk)
	{
		int deltaX = currentPlayerChunk.X - previousPlayerChunk.X;
		int deltaY = currentPlayerChunk.Y - previousPlayerChunk.Y;
		if (Mathf.Abs(deltaX) > 1 || Mathf.Abs(deltaY) > 1)
		{
			SpawnTrackersForInitialOuterChunks(currentPlayerChunk);
			SpawnEnemyShipsForOuterRing(currentPlayerChunk);
			return;
		}

		// Only chunks that have just crossed from the surrounding 3x3 into the
		// outer ring become eligible. A cleared nearby chunk therefore cannot
		// respawn threats until it has genuinely left the protection box.
		for (int y = -1; y <= 1; y++)
		{
			for (int x = -1; x <= 1; x++)
			{
				Vector2I chunk = new(previousPlayerChunk.X + x, previousPlayerChunk.Y + y);
				if (GetChunkDistance(chunk, currentPlayerChunk) != 2)
					continue;
				SpawnTrackersForChunkVisit(chunk);
				SpawnEnemyShipsForChunk(chunk, false);
			}
		}
	}

	private void SpawnEnemyShipsForOuterRing(Vector2I centerChunk)
	{
		if (!_enemyShipsUnlocked)
			return;
		for (int y = -2; y <= 2; y++)
		{
			for (int x = -2; x <= 2; x++)
			{
				if (Mathf.Max(Mathf.Abs(x), Mathf.Abs(y)) == 2)
					SpawnEnemyShipsForChunk(new Vector2I(centerChunk.X + x, centerChunk.Y + y), false);
			}
		}
	}

	private void SpawnWatchersForEligibleActiveChunks(Vector2I playerChunk)
	{
		if (!_watchersUnlocked)
			return;
		foreach (Vector2I chunk in _generatedChunks)
		{
			if (!IsInsideProtectionBox(chunk, playerChunk))
				SpawnWatcherForChunk(chunk);
		}
	}

	private void SpawnWatcherForChunk(Vector2I chunk, bool forceSpawn = false)
	{
		if (!PrepareWatcherSpawnRoll(chunk, out RandomNumberGenerator random))
			return;
		if (!forceSpawn && random.Randf() > Mathf.Clamp(WatcherSpawnChance, 0.0f, 1.0f))
			return;
		SpawnWatcherAt(chunk, random);
	}

	private bool PrepareWatcherSpawnRoll(Vector2I chunk, out RandomNumberGenerator random)
	{
		random = new RandomNumberGenerator();
		if (!_watchersUnlocked || WatcherBossScene == null || !_watcherSpawnRolledChunks.Add(chunk))
			return false;

		// One four-percent deterministic roll per eligible world chunk keeps the
		// Watcher rare (one encounter per twenty-five chunks on average) without
		// allowing repeated visits to reroll a cleared location.
		int spawnAttempt = _watcherSpawnAttempts.GetValueOrDefault(chunk) + 1;
		_watcherSpawnAttempts[chunk] = spawnAttempt;
		random.Seed = GetChunkSeed(chunk) ^ 0xA24BAED4963EE407UL ^ (ulong)spawnAttempt * 374761393UL;
		return true;
	}

	private void SpawnWatcherAt(Vector2I chunk, RandomNumberGenerator random)
	{
		if (WatcherBossScene == null)
			return;
		WatcherBossController? watcher = SpawnEntity(
			WatcherBossScene,
			_activeEntities,
			$"Watcher_{chunk.X}_{chunk.Y}",
			chunk,
			random,
			ActiveEnemySpawnClearanceRadius,
			avoidWorldObjectOverlap: false,
			collisionRadius: 50.0f) as WatcherBossController;
		if (watcher == null)
			return;

		Vector2 arenaRadius = new(
			Mathf.Max(64.0f, ChunkSize.X * 0.5f),
			Mathf.Max(64.0f, ChunkSize.Y * 0.5f));
		RegisterWatcherArena(watcher.GlobalPosition, arenaRadius);
		ClearAsteroidsFromWatcherArena(watcher.GlobalPosition, arenaRadius);
		ClearHostilesFromWatcherArena(watcher.GlobalPosition, arenaRadius);
	}

	private void RegisterWatcherArena(Vector2 center, Vector2 radius)
	{
		_watcherArenas.Add(new WatcherArena(center, radius));
	}

	private void ClearAsteroidsFromWatcherArena(Vector2 center, Vector2 radius)
	{
		foreach (Node child in _passiveEntities.GetChildren())
		{
			if (child is BreakableEntityController asteroid && IsInsideWatcherArena(asteroid.GlobalPosition, center, radius))
				asteroid.QueueFree();
		}
	}

	private void ClearHostilesFromWatcherArena(Vector2 center, Vector2 radius)
	{
		// The Watcher's cleared room is not just an asteroid-free visual space.
		// Remove both kinds of existing hostile, using the same padded area future
		// hostile generation observes. This also runs for a forced F7 Watcher.
		foreach (Node child in _activeEntities.GetChildren())
		{
			if (child is ActiveEnemyController tracker && IsInsideWatcherHostileExclusion(tracker.GlobalPosition, center, radius))
				tracker.QueueFree();
			else if (child is EnemyShipController ship && IsInsideWatcherHostileExclusion(ship.GlobalPosition, center, radius))
				ship.QueueFree();
		}
	}

	private bool IsInsideAnyWatcherArena(Vector2 position)
	{
		foreach (WatcherArena arena in _watcherArenas)
		{
			if (IsInsideWatcherArena(position, arena.Center, arena.Radius))
				return true;
		}
		return false;
	}

	private bool IsInsideAnyWatcherHostileExclusion(Vector2 position)
	{
		foreach (WatcherArena arena in _watcherArenas)
		{
			if (IsInsideWatcherHostileExclusion(position, arena.Center, arena.Radius))
				return true;
		}
		return false;
	}

	private static bool IsInsideWatcherArena(Vector2 position, Vector2 center, Vector2 radius)
	{
		Vector2 safeRadius = new(Mathf.Max(1.0f, radius.X), Mathf.Max(1.0f, radius.Y));
		Vector2 relative = position - center;
		return relative.X * relative.X / (safeRadius.X * safeRadius.X)
			+ relative.Y * relative.Y / (safeRadius.Y * safeRadius.Y) <= 1.0f;
	}

	private bool IsInsideWatcherHostileExclusion(Vector2 position, Vector2 center, Vector2 radius)
	{
		Vector2 paddedRadius = radius + Vector2.One * Mathf.Max(0.0f, WatcherHostileExclusionPadding);
		return IsInsideWatcherArena(position, center, paddedRadius);
	}

	/// <summary>Only one Watcher may own the active boss encounter at once.</summary>
	public bool TryBeginWatcherEncounter(WatcherBossController watcher)
	{
		if (!IsInstanceValid(watcher))
			return false;
		if (IsInstanceValid(_engagedWatcher) && _engagedWatcher != watcher)
			return false;
		_engagedWatcher = watcher;
		return true;
	}

	public void NotifyWatcherDefeated(WatcherBossController watcher)
	{
		if (_engagedWatcher == watcher)
			_engagedWatcher = null;
	}

#if DEBUG
	/// <summary>
	/// Development-only encounter helper. F7 guarantees one dormant Watcher in
	/// the outer generated ring directly ahead of the player, using movement
	/// direction first and ship aim when the player is stationary. It never uses
	/// a chance roll for this forced demo encounter.
	/// </summary>
	public bool DebugRerollOffscreenChunksForWatcher()
	{
		if (!_watchersUnlocked || _player == null || WatcherBossScene == null)
			return false;

		foreach (Node child in _activeEntities.GetChildren())
		{
			if (child is not WatcherBossController watcher)
				continue;
			// Never interrupt a live boss encounter. A dormant Watcher, on the
			// other hand, is replaced so pressing F7 always means "put the demo
			// encounter in front of me now," not "hunt an old random spawn."
			if (watcher.IsEngaged)
				return true;
			_watcherArenas.RemoveAll(arena => arena.Center.DistanceSquaredTo(watcher.GlobalPosition) < 1.0f);
			watcher.QueueFree();
		}

		Vector2I playerChunk = GetChunk(_player.GlobalPosition);
		Vector2 travelDirection = GetDebugWatcherTravelDirection();
		List<Vector2I> candidates = new();
		foreach (Vector2I chunk in _generatedChunks)
		{
			// Prefer the outer edge of the active 5x5. It stays off-camera but is
			// the first eligible ring the player reaches in their chosen direction.
			if (GetChunkDistance(chunk, playerChunk) != Mathf.Max(1, GenerationRadius)
				|| IsInsideProtectionBox(chunk, playerChunk)
				|| IsChunkVisible(chunk))
				continue;
			candidates.Add(chunk);
		}
		// If a viewport arrangement happens to intersect every outer-edge chunk,
		// retain the same directional guarantee with any eligible off-screen chunk.
		if (candidates.Count == 0)
		{
			foreach (Vector2I chunk in _generatedChunks)
			{
				if (!IsInsideProtectionBox(chunk, playerChunk) && !IsChunkVisible(chunk))
					candidates.Add(chunk);
			}
		}
		if (candidates.Count == 0)
			return false;

		candidates.Sort((first, second) =>
		{
			Vector2 firstOffset = GetChunkCenter(first) - _player.GlobalPosition;
			Vector2 secondOffset = GetChunkCenter(second) - _player.GlobalPosition;
			float firstAlignment = firstOffset.LengthSquared() <= 0.001f ? -1.0f : travelDirection.Dot(firstOffset.Normalized());
			float secondAlignment = secondOffset.LengthSquared() <= 0.001f ? -1.0f : travelDirection.Dot(secondOffset.Normalized());
			int alignmentOrder = secondAlignment.CompareTo(firstAlignment);
			if (alignmentOrder != 0)
				return alignmentOrder;
			return firstOffset.LengthSquared().CompareTo(secondOffset.LengthSquared());
		});

		Vector2I selectedChunk = candidates[0];
		// Remove only the chosen chunk's previous result, then consume one fresh
		// deterministic seed for its placement. There is deliberately no 1-in-25
		// test here: F7's promise is a Watcher in the requested direction.
		_watcherSpawnRolledChunks.Remove(selectedChunk);
		if (!PrepareWatcherSpawnRoll(selectedChunk, out RandomNumberGenerator selectedRandom))
			return false;
		SpawnWatcherAt(selectedChunk, selectedRandom);
		return true;
	}

	private Vector2 GetDebugWatcherTravelDirection()
	{
		if (_player is PlayerController player)
		{
			if (player.Velocity.LengthSquared() > 4.0f)
				return player.Velocity.Normalized();
			Vector2 cursorAim = player.GlobalPosition.DirectionTo(player.GetGlobalMousePosition());
			if (cursorAim.LengthSquared() > 0.001f)
				return cursorAim;
			Vector2 shipForward = -player.GlobalTransform.Y;
			if (shipForward.LengthSquared() > 0.001f)
				return shipForward.Normalized();
		}
		return Vector2.Up;
	}

	private bool IsChunkVisible(Vector2I chunk)
	{
		Camera2D? camera = GetViewport().GetCamera2D();
		Vector2 viewSize = GetViewportRect().Size * (camera?.Zoom ?? Vector2.One);
		Vector2 viewCenter = camera?.GlobalPosition ?? _player?.GlobalPosition ?? Vector2.Zero;
		Rect2 viewRect = new(viewCenter - viewSize * 0.5f, viewSize);
		Rect2 chunkRect = new(new Vector2(chunk.X * ChunkSize.X, chunk.Y * ChunkSize.Y), ChunkSize);
		return viewRect.Intersects(chunkRect);
	}
#endif

	private void SpawnTrackersForChunk(Vector2I chunk, int seedVisit, string nameSuffix)
	{
		if (!_trackersUnlocked || HasTrackerInChunk(chunk) || _random.Randf() < Mathf.Clamp(SafeChunkChance, 0.0f, 1.0f) || ActiveEnemyScene == null)
			return;

		RandomNumberGenerator random = new();
		random.Seed = GetChunkSeed(chunk) ^ (ulong)(seedVisit + 1) * 83492791UL;
		float trackerClearance = Mathf.Max(ActiveEnemySpawnClearanceRadius, GetChunkHalfClearance());
		int trackerCount = random.RandiRange(Mathf.Max(1, ActiveEnemiesMinPerChunk), Mathf.Max(1, ActiveEnemiesMaxPerChunk));
		for (int i = 0; i < trackerCount; i++)
			SpawnEntity(ActiveEnemyScene, _activeEntities, $"Active_{chunk.X}_{chunk.Y}_{nameSuffix}_{i}", chunk, random, trackerClearance,
				avoidWorldObjectOverlap: true, collisionRadius: 22.0f, avoidWatcherArena: true, avoidWatcherHostileExclusion: true);
	}

	private bool HasTrackerInChunk(Vector2I chunk)
	{
		foreach (Node child in _activeEntities.GetChildren())
		{
			if (child is ActiveEnemyController tracker && GetChunk(tracker.GlobalPosition) == chunk)
				return true;
		}
		return false;
	}

	private void RemoveTrackersOutsideActiveRadius(Vector2I playerChunk)
	{
		int radius = Mathf.Max(0, GenerationRadius);
		foreach (Node child in _activeEntities.GetChildren())
		{
			// Tracker asteroids are recycled outside the active window. Enemy ships
			// persist so an off-screen ship remains part of the generated world.
			if (child is not ActiveEnemyController tracker)
				continue;
			Vector2I trackerChunk = GetChunk(tracker.GlobalPosition);
			if (Mathf.Abs(trackerChunk.X - playerChunk.X) > radius || Mathf.Abs(trackerChunk.Y - playerChunk.Y) > radius)
				tracker.QueueFree();
		}
	}

	private void UpdatePhysicsWindow(Vector2I playerChunk)
	{
		const int physicsRadius = 1;
		foreach (Node child in _passiveEntities.GetChildren())
		{
			if (child is BreakableEntityController asteroid)
			{
				Vector2I chunk = GetChunk(asteroid.GlobalPosition);
				bool enabled = Mathf.Abs(chunk.X - playerChunk.X) <= physicsRadius && Mathf.Abs(chunk.Y - playerChunk.Y) <= physicsRadius;
				asteroid.SetSimulationEnabled(enabled);
			}
		}
		foreach (Node child in _activeEntities.GetChildren())
		{
			if (child is ActiveEnemyController tracker)
			{
				Vector2I chunk = GetChunk(tracker.GlobalPosition);
				bool enabled = Mathf.Abs(chunk.X - playerChunk.X) <= physicsRadius && Mathf.Abs(chunk.Y - playerChunk.Y) <= physicsRadius;
				tracker.SetWithinPhysicsWindow(enabled);
			}
			else if (child is EnemyShipController enemyShip)
			{
				Vector2I chunk = GetChunk(enemyShip.GlobalPosition);
				int chunkDistance = Mathf.Max(Mathf.Abs(chunk.X - playerChunk.X), Mathf.Abs(chunk.Y - playerChunk.Y));
				const int enemyShipTrackingChunkRadius = 5;
				if (enemyShip.HasTargetLock && chunkDistance >= enemyShipTrackingChunkRadius)
					enemyShip.ClearTargetLock();
				bool enabled = chunkDistance <= physicsRadius || (enemyShip.HasTargetLock && chunkDistance < enemyShipTrackingChunkRadius);
				enemyShip.SetWithinPhysicsWindow(enabled);
			}
		}
	}

	private void RemovePassiveAsteroidsOutsideActiveRadius(Vector2I playerChunk)
	{
		int radius = Mathf.Max(0, GenerationRadius);
		HashSet<Vector2I> unloadedChunks = new();
		foreach (Node child in _passiveEntities.GetChildren())
		{
			if (child is not Node2D asteroid)
				continue;
			Vector2I asteroidChunk = GetChunk(asteroid.GlobalPosition);
			if (Mathf.Abs(asteroidChunk.X - playerChunk.X) > radius || Mathf.Abs(asteroidChunk.Y - playerChunk.Y) > radius)
			{
				unloadedChunks.Add(asteroidChunk);
				asteroid.QueueFree();
			}
		}
		foreach (Vector2I chunk in unloadedChunks)
			_generatedChunks.Remove(chunk);
	}

	private void GenerateChunk(Vector2I chunk, bool isInitialGeneration)
	{
		if (PassiveEntityScene == null || ActiveEnemyScene == null || EnemyShipScene == null)
		{
			GD.PrintErr("MapGen could not load the entity scenes.");
			return;
		}

		RandomNumberGenerator random = new();
		random.Seed = GetChunkSeed(chunk);
		if (_generatedChunks.Add(chunk))
		{
			float asteroidClearance = isInitialGeneration ? Mathf.Max(PlayerClearanceRadius, GetChunkHalfClearance()) : 0.0f;
			int passiveCount = GetPassiveCountForChunk();
			for (int i = 0; i < passiveCount; i++)
				SpawnEntity(PassiveEntityScene, _passiveEntities, $"Passive_{chunk.X}_{chunk.Y}_{i}", chunk, random, asteroidClearance,
					avoidWatcherArena: true);
			if (!IsInsideProtectionBox(chunk, GetChunk(_player?.GlobalPosition ?? Vector2.Zero)))
			{
				SpawnWatcherForChunk(chunk);
				// New edge chunks enter the active 5x5 window outside the protected
				// 3x3 area. They need their tracker roll now, rather than only after
				// they have travelled behind the player.
				SpawnTrackersForChunk(chunk, _chunkVisitCounts.GetValueOrDefault(chunk), "generated");
				SpawnEnemyShipsForChunk(chunk, isInitialGeneration);
			}
		}
	}

	private void SpawnEnemyShipsForChunk(Vector2I chunk, bool isInitialGeneration)
	{
		if (!_enemyShipsUnlocked || EnemyShipScene == null || HasEnemyShipInChunk(chunk)
			|| !_queuedEnemyShipChunks.Add(chunk))
			return;
		_pendingEnemyShipSpawns.Enqueue(new EnemyShipSpawnRequest(chunk, isInitialGeneration));
	}

	private void SpawnEnemyShipsForChunkNow(Vector2I chunk, bool isInitialGeneration)
	{
		if (!_enemyShipsUnlocked || EnemyShipScene == null || HasEnemyShipInChunk(chunk))
			return;
		int spawnAttempt = _enemyShipSpawnAttempts.GetValueOrDefault(chunk) + 1;
		_enemyShipSpawnAttempts[chunk] = spawnAttempt;
		RandomNumberGenerator random = new();
		random.Seed = GetChunkSeed(chunk) ^ 0xC6A4A7935BD1E995UL ^ (ulong)spawnAttempt * 2246822519UL;
		if (random.Randf() > Mathf.Clamp(EnemyShipSpawnChance, 0.0f, 1.0f))
			return;
		float clearance = isInitialGeneration
			? Mathf.Max(ActiveEnemySpawnClearanceRadius, GetChunkHalfClearance())
			: ActiveEnemySpawnClearanceRadius;
		int count = random.RandiRange(Mathf.Max(1, EnemyShipsMinPerChunk), Mathf.Max(1, EnemyShipsMaxPerChunk));
		List<EnemyShipController> spawnedShips = new();
		for (int i = 0; i < count; i++)
		{
			if (SpawnEntity(EnemyShipScene, _activeEntities, $"EnemyShip_{chunk.X}_{chunk.Y}_{i}", chunk, random, clearance,
				avoidWorldObjectOverlap: true, collisionRadius: 18.0f, avoidWatcherHostileExclusion: true) is EnemyShipController ship)
			{
				ConfigureSpawnedEnemyShipPhysics(ship);
				spawnedShips.Add(ship);
			}
		}
		if (spawnedShips.Count == 2)
		{
			spawnedShips[0].LinkWith(spawnedShips[1]);
			spawnedShips[1].LinkWith(spawnedShips[0]);
		}
	}

	private void ConfigureSpawnedEnemyShipPhysics(EnemyShipController ship)
	{
		if (_player == null || !IsInstanceValid(ship))
			return;
		const int physicsRadius = 1;
		const int trackingRadius = 5;
		int distance = GetChunkDistance(GetChunk(ship.GlobalPosition), GetChunk(_player.GlobalPosition));
		ship.SetWithinPhysicsWindow(distance <= physicsRadius || (ship.HasTargetLock && distance < trackingRadius));
	}

	//public async void ShowEnemyWarning()
	//{
	//	if (_hasShownFirstEnemyWarning)
	//		return;

	//	_hasShownFirstEnemyWarning = true;
	//	_enemyWarningLabel ??= GetNode<Label>("EnemyWarning/Label");
	//	_enemyWarningLabel.Show();

	//	await ToSignal(GetTree().CreateTimer(3.0, true), SceneTreeTimer.SignalName.Timeout);
	//	_enemyWarningLabel.Hide();
	//}
	private bool HasEnemyShipInChunk(Vector2I chunk)
	{
		foreach (Node child in _activeEntities.GetChildren())
		{
			if (child is EnemyShipController ship && GetChunk(ship.GlobalPosition) == chunk)
				return true;
		}
		return false;
	}

	/// <summary>
	/// Ships may populate the whole generated world, but only a readable wing of
	/// nearby ships may actively pursue the player at once.
	/// </summary>
	public bool CanEnemyShipAcquireTargetLock(EnemyShipController ship)
	{
		if (_player == null || !IsInstanceValid(ship))
			return false;
		Vector2I playerChunk = GetChunk(_player.GlobalPosition);
		if (GetChunkDistance(GetChunk(ship.GlobalPosition), playerChunk) > 1)
			return false;

		int count = 0;
		foreach (Node child in _activeEntities.GetChildren())
		{
			if (child is EnemyShipController candidate
				&& IsInstanceValid(candidate)
				&& candidate.HasTargetLock)
			{
				count++;
			}
		}
		return count < Mathf.Max(1, MaxEnemyShipsFollowingPlayer);
	}

	private static bool IsInsideProtectionBox(Vector2I chunk, Vector2I playerChunk) => GetChunkDistance(chunk, playerChunk) <= 1;

	private static int GetChunkDistance(Vector2I first, Vector2I second) => Mathf.Max(Mathf.Abs(first.X - second.X), Mathf.Abs(first.Y - second.Y));

	private int GetPassiveCountForChunk()
	{
		float referenceArea = Mathf.Max(1.0f, ReferenceChunkSize * ReferenceChunkSize);
		float chunkArea = Mathf.Max(1.0f, ChunkSize.X * ChunkSize.Y);
		return Mathf.Max(0, Mathf.CeilToInt(PassiveEntitiesPerChunk * chunkArea / referenceArea * Mathf.Max(0.0f, PassiveDensityMultiplier)));
	}

	private float GetChunkHalfClearance() => Mathf.Min(ChunkSize.X, ChunkSize.Y) * 0.5f;

	private Node2D? SpawnEntity(
		PackedScene scene,
		Node2D container,
		string entityName,
		Vector2I chunk,
		RandomNumberGenerator random,
		float playerClearance,
		bool avoidWorldObjectOverlap = false,
		float collisionRadius = 22.0f,
		bool avoidWatcherArena = false,
		bool avoidWatcherHostileExclusion = false)
	{
		Vector2? spawnPosition = null;
		// Chunks are sparse, so a small bounded probe count finds an open point
		// without causing a visible hitch by repeatedly scanning the whole map as a
		// tracker or ship is loaded.
		for (int attempt = 0; attempt < 10; attempt++)
		{
			Vector2 position = new(
				chunk.X * ChunkSize.X + _randomChunkCoordinate(random, ChunkSize.X),
				chunk.Y * ChunkSize.Y + _randomChunkCoordinate(random, ChunkSize.Y));
			if (_player != null && position.DistanceTo(_player.GlobalPosition) < playerClearance)
				continue;
			if (avoidWatcherArena && IsInsideAnyWatcherArena(position))
				continue;
			if (avoidWatcherHostileExclusion && IsInsideAnyWatcherHostileExclusion(position))
				continue;
			if (IsSpawnPositionFree(container, position, collisionRadius, avoidWorldObjectOverlap))
			{
				spawnPosition = position;
				break;
			}
		}
		if (spawnPosition == null)
			spawnPosition = FindChunkEdgeSpawnPosition(container, chunk, playerClearance, collisionRadius, avoidWorldObjectOverlap, avoidWatcherArena, avoidWatcherHostileExclusion);
		if (spawnPosition == null)
			return null;

		Node2D entity = scene.Instantiate<Node2D>();
		entity.Name = entityName;
		// Set transform before entering the tree so the first rendered frame is at its final position.
		entity.Position = container.ToLocal(spawnPosition.Value);
		if (entity is not EnemyShipController && entity is not WatcherBossController)
		{
			entity.Rotation = random.RandiRange(0, 3) * Mathf.Pi / 2.0f;
			if (random.Randf() < 0.5f)
				entity.Scale = new Vector2(-1.0f, 1.0f);
		}
		container.AddChild(entity);
		return entity;
	}

	private Vector2? FindChunkEdgeSpawnPosition(
		Node2D container,
		Vector2I chunk,
		float playerClearance,
		float collisionRadius,
		bool avoidWorldObjectOverlap,
		bool avoidWatcherArena,
		bool avoidWatcherHostileExclusion)
	{
		Vector2 origin = new(chunk.X * ChunkSize.X, chunk.Y * ChunkSize.Y);
		Vector2[] candidates =
		{
			origin + new Vector2(40.0f, 40.0f),
			origin + new Vector2(ChunkSize.X - 40.0f, 40.0f),
			origin + new Vector2(40.0f, ChunkSize.Y - 40.0f),
			origin + new Vector2(ChunkSize.X - 40.0f, ChunkSize.Y - 40.0f)
		};
		foreach (Vector2 candidate in candidates)
		{
			if (avoidWatcherArena && IsInsideAnyWatcherArena(candidate))
				continue;
			if (avoidWatcherHostileExclusion && IsInsideAnyWatcherHostileExclusion(candidate))
				continue;
			if ((_player == null || candidate.DistanceTo(_player.GlobalPosition) >= playerClearance)
				&& IsSpawnPositionFree(container, candidate, collisionRadius, avoidWorldObjectOverlap))
				return candidate;
		}
		return null;
	}

	private bool IsSpawnPositionFree(Node2D container, Vector2 position, float collisionRadius, bool avoidWorldObjectOverlap)
	{
		foreach (Node child in container.GetChildren())
		{
			if (child is Node2D other && other.GlobalPosition.DistanceTo(position) < 72.0f)
				return false;
		}

		if (!avoidWorldObjectOverlap)
			return true;

		// Trackers and ships must never materialize inside any already-generated
		// collider. The explicit container checks catch entities added this frame
		// before the physics server has synchronized. Avoid scanning the container
		// we already checked above a second time (the active-hostile case).
		if ((container != _passiveEntities && OverlapsSpawnedEntity(_passiveEntities, position, collisionRadius))
			|| (container != _activeEntities && OverlapsSpawnedEntity(_activeEntities, position, collisionRadius))
			|| (_player != null && OverlapsNode(_player, position, collisionRadius)))
			return false;

		CircleShape2D shape = new() { Radius = collisionRadius };
		PhysicsShapeQueryParameters2D query = new()
		{
			Shape = shape,
			Transform = new Transform2D(0.0f, position),
			CollisionMask = uint.MaxValue,
			CollideWithBodies = true,
			CollideWithAreas = true
		};
		return GetWorld2D().DirectSpaceState.IntersectShape(query, 1).Count == 0;
	}

	private static bool OverlapsSpawnedEntity(Node2D container, Vector2 position, float collisionRadius)
	{
		foreach (Node child in container.GetChildren())
		{
			if (child is Node2D other && OverlapsNode(other, position, collisionRadius))
				return true;
		}
		return false;
	}

	private static bool OverlapsNode(Node2D node, Vector2 position, float collisionRadius)
	{
		CollisionShape2D? collider = node.GetNodeOrNull<CollisionShape2D>("CollisionShape2D");
		if (collider?.Shape == null || collider.Disabled)
			return false;
		float otherRadius = collider.Shape switch
		{
			CircleShape2D circle => circle.Radius * Mathf.Max(Mathf.Abs(node.GlobalScale.X), Mathf.Abs(node.GlobalScale.Y)),
			RectangleShape2D rectangle => rectangle.Size.Length() * 0.5f * Mathf.Max(Mathf.Abs(node.GlobalScale.X), Mathf.Abs(node.GlobalScale.Y)),
			_ => 22.0f
		};
		return node.GlobalPosition.DistanceTo(position) < collisionRadius + otherRadius;
	}

	private static float _randomChunkCoordinate(RandomNumberGenerator random, float dimension)
	{
		return random.RandfRange(32.0f, Mathf.Max(32.0f, dimension - 32.0f));
	}

	private Vector2I GetChunk(Vector2 position)
	{
		float width = Mathf.Max(64.0f, ChunkSize.X);
		float height = Mathf.Max(64.0f, ChunkSize.Y);
		return new Vector2I(Mathf.FloorToInt(position.X / width), Mathf.FloorToInt(position.Y / height));
	}

	private Vector2 GetChunkCenter(Vector2I chunk) => new(
		(chunk.X + 0.5f) * ChunkSize.X,
		(chunk.Y + 0.5f) * ChunkSize.Y);

	private static ulong GetChunkSeed(Vector2I chunk)
	{
		ulong x = unchecked((ulong)(long)chunk.X);
		ulong y = unchecked((ulong)(long)chunk.Y);
		ulong seed = (x * 73856093UL) ^ (y * 19349663UL) ^ 0x9E3779B97F4A7C15UL;
		return seed == 0 ? 1UL : seed;
	}
}
