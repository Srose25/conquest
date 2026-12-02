#nullable enable
using Godot;

/// <summary>
/// A continuous top-right Watcher bar with the same ruby/steel treatment as
/// the player HUD. Boss damage consumes the bar from left to right and batches
/// rapid hits before the short shield-style drain animation begins.
/// </summary>
public partial class WatcherBossHealthBar : Control
{
	public WatcherBossController? Watcher { get; set; }

	private const float Width = 320.0f;
	private const float Height = 18.0f;
	private const float Border = 2.0f;
	private const float DamageAnimationSeconds = 1.0f / 8.0f;
	private const float HitCollectionSeconds = 0.20f;
	private const float HitShakeDuration = 0.18f;
	private Label _nameLabel = null!;
	private float _displayedHealth = -1.0f;
	private float _lastObservedHealth = -1.0f;
	private float _pendingHealthTarget;
	private float _healthDisplayStart;
	private float _healthDisplayTarget;
	private float _hitCollectionElapsed = -1.0f;
	private float _lossAnimationElapsed = -1.0f;
	private float _hitShakeElapsed = -1.0f;
	private bool _showLossFlash;
	private float _fadeInElapsed = -1.0f;
	private float _fadeInDuration;

	public override void _Ready()
	{
		Name = "WatcherBossHealthBar";
		MouseFilter = MouseFilterEnum.Ignore;
		SetAnchorsPreset(LayoutPreset.TopRight);
		OffsetLeft = -Width - 24.0f;
		OffsetTop = 24.0f;
		OffsetRight = -24.0f;
		OffsetBottom = Height + 52.0f;

		_nameLabel = new Label
		{
			Text = "WATCHER",
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
			MouseFilter = MouseFilterEnum.Ignore,
			Position = new Vector2(0.0f, Height + 5.0f),
			Size = new Vector2(Width, 22.0f)
		};
		FontFile? oxanium = GD.Load<FontFile>("res://Fonts/Oxanium/Oxanium-VariableFont_wght.ttf");
		if (oxanium != null)
		{
			// Use the variable font's actual weight axis, rather than simulated
			// duplicate lettering, so WATCHER is genuinely bold.
			FontVariation boldOxanium = new()
			{
				BaseFont = oxanium,
				VariationOpentype = new Godot.Collections.Dictionary { ["wght"] = 800 }
			};
			_nameLabel.AddThemeFontOverride("font", boldOxanium);
		}
		_nameLabel.AddThemeFontSizeOverride("font_size", 18);
		AddChild(_nameLabel);
		QueueRedraw();
	}

	/// <summary>
	/// The Watcher creates this HUD at the moment its first bolt lands. Seed it
	/// with its pre-hit full value so that first hit receives the same batched
	/// white-loss preview and shake as every later hit.
	/// </summary>
	public void PrimeFullHealth(float fullHealth)
	{
		_displayedHealth = Mathf.Max(0.0f, fullHealth);
		_lastObservedHealth = _displayedHealth;
		_healthDisplayStart = _displayedHealth;
		_healthDisplayTarget = _displayedHealth;
		_pendingHealthTarget = _displayedHealth;
	}

	public void FadeIn(float durationSeconds)
	{
		_fadeInDuration = Mathf.Max(0.0f, durationSeconds);
		_fadeInElapsed = 0.0f;
		Modulate = new Color(1.0f, 1.0f, 1.0f, _fadeInDuration <= 0.0f ? 1.0f : 0.0f);
	}

	public override void _Process(double delta)
	{
		if (!IsInstanceValid(Watcher) || Watcher!.IsDefeated)
		{
			QueueFree();
			return;
		}
		UpdateHealthDisplay((float)delta);
		if (_fadeInElapsed >= 0.0f)
		{
			_fadeInElapsed += (float)delta;
			float alpha = _fadeInDuration <= 0.0f ? 1.0f : Mathf.Clamp(_fadeInElapsed / _fadeInDuration, 0.0f, 1.0f);
			Modulate = new Color(1.0f, 1.0f, 1.0f, alpha);
			if (alpha >= 1.0f)
				_fadeInElapsed = -1.0f;
		}
		QueueRedraw();
	}

	public override void _Draw()
	{
		DrawSetTransform(GetHitShakeOffset());
		Rect2 outer = new(Vector2.Zero, new Vector2(Width, Height));
		Rect2 inner = outer.Grow(-Border);
		DrawMetalGradient(outer);
		DrawEmptySteelFill(inner);

		float maxHealth = Mathf.Max(1.0f, Watcher?.MaxHealth ?? 1.0f);
		float displayHealth = _displayedHealth >= 0.0f ? _displayedHealth : Watcher?.Health ?? 0.0f;
		float fillWidth = inner.Size.X * Mathf.Clamp(displayHealth / maxHealth, 0.0f, 1.0f);
		if (fillWidth > 0.0f)
		{
			// The depleted portion deliberately grows from left to right, leaving
			// the remaining ruby health anchored against the bar's right edge.
			DrawRubyFill(new Rect2(inner.End - new Vector2(fillWidth, inner.Size.Y), new Vector2(fillWidth, inner.Size.Y)));
		}
		DrawLossFlash(inner, maxHealth);
		DrawSetTransform(Vector2.Zero);
	}

	private void UpdateHealthDisplay(float delta)
	{
		if (Watcher == null)
			return;
		float actualHealth = Watcher.Health;
		if (_displayedHealth < 0.0f)
		{
			_displayedHealth = actualHealth;
			_lastObservedHealth = actualHealth;
			_healthDisplayTarget = actualHealth;
			return;
		}

		if (actualHealth < _lastObservedHealth - 0.001f)
		{
			// Resetting this on every hit keeps a six-shot burst visibly punchy,
			// matching the player's health-bar feedback rather than letting the
			// shake expire halfway through a rapid damage sequence.
			_hitShakeElapsed = 0.0f;
			if (_hitCollectionElapsed < 0.0f)
			{
				_healthDisplayStart = _displayedHealth;
				_lossAnimationElapsed = 0.0f;
				_showLossFlash = true;
			}
			_pendingHealthTarget = actualHealth;
			_healthDisplayTarget = actualHealth;
			_hitCollectionElapsed = HitCollectionSeconds;
		}
		_lastObservedHealth = actualHealth;
		if (_hitShakeElapsed >= 0.0f)
		{
			_hitShakeElapsed += delta;
			if (_hitShakeElapsed >= HitShakeDuration)
				_hitShakeElapsed = -1.0f;
		}

		if (_hitCollectionElapsed >= 0.0f)
		{
			_hitCollectionElapsed -= delta;
			if (_hitCollectionElapsed <= 0.0f)
			{
				_healthDisplayTarget = _pendingHealthTarget;
				_lossAnimationElapsed = 0.0f;
				_hitCollectionElapsed = -1.0f;
			}
		}

		if (_hitCollectionElapsed >= 0.0f || _lossAnimationElapsed < 0.0f)
			return;
		_lossAnimationElapsed += delta;
		float progress = Mathf.Clamp(_lossAnimationElapsed / DamageAnimationSeconds, 0.0f, 1.0f);
		_displayedHealth = Mathf.Lerp(_healthDisplayStart, _healthDisplayTarget, Mathf.Ease(progress, -1.4f));
		if (progress >= 1.0f)
		{
			_lossAnimationElapsed = -1.0f;
			_showLossFlash = false;
		}
	}

	private void DrawLossFlash(Rect2 inner, float maxHealth)
	{
		if (!_showLossFlash || _displayedHealth <= _healthDisplayTarget)
			return;
		float targetWidth = inner.Size.X * Mathf.Clamp(_healthDisplayTarget / maxHealth, 0.0f, 1.0f);
		float currentWidth = inner.Size.X * Mathf.Clamp(_displayedHealth / maxHealth, 0.0f, 1.0f);
		// This is the exact mirror of HealthBarController's shield preview. The
		// player shield fills left-to-right, so its pending loss occupies
		// [targetWidth, currentWidth]. The Watcher fills right-to-left, therefore
		// the pending white damage occupies [right-currentWidth, right-targetWidth]
		// inside the ruby fill—not the already empty section at the far left.
		float left = inner.End.X - currentWidth;
		float right = inner.End.X - targetWidth;
		if (right > left)
			DrawRect(new Rect2(new Vector2(left, inner.Position.Y), new Vector2(right - left, inner.Size.Y)), Colors.White);
	}

	private void DrawRubyFill(Rect2 rect)
	{
		int rows = Mathf.Max(1, Mathf.CeilToInt(rect.Size.Y));
		float rowHeight = rect.Size.Y / rows;
		for (int row = 0; row < rows; row++)
		{
			float t = (row + 0.5f) / rows;
			DrawRect(new Rect2(rect.Position + Vector2.Down * row * rowHeight, new Vector2(rect.Size.X, rowHeight + 0.1f)), GetRubyColor(t));
		}
		DrawRect(new Rect2(rect.Position + Vector2.Down * Mathf.Min(2.0f, rect.Size.Y * 0.22f), new Vector2(rect.Size.X, 1.0f)), new Color(1.0f, 0.88f, 0.92f, 0.82f));
	}

	private void DrawEmptySteelFill(Rect2 rect)
	{
		int rows = Mathf.Max(1, Mathf.CeilToInt(rect.Size.Y));
		float rowHeight = rect.Size.Y / rows;
		for (int row = 0; row < rows; row++)
		{
			float t = (row + 0.5f) / rows;
			DrawRect(new Rect2(rect.Position + Vector2.Down * row * rowHeight, new Vector2(rect.Size.X, rowHeight + 0.1f)), GetMetalColor(t) * new Color(0.17f, 0.055f, 0.065f, 1.0f));
		}
	}

	private void DrawMetalGradient(Rect2 rect)
	{
		int rows = Mathf.Max(1, Mathf.CeilToInt(rect.Size.Y));
		float rowHeight = rect.Size.Y / rows;
		for (int row = 0; row < rows; row++)
		{
			float inset = GetCornerInset(row, rows);
			DrawRect(new Rect2(rect.Position + new Vector2(inset, row * rowHeight), new Vector2(rect.Size.X - inset * 2.0f, rowHeight + 0.1f)), GetMetalColor((row + 0.5f) / rows));
		}
	}

	private static Color GetMetalColor(float t)
	{
		Color topEdge = new("5a6972");
		Color highlight = new("f5fdff");
		Color midTone = new("82949e");
		Color bottomEdge = new("c9d9e0");
		return t < 0.20f ? topEdge.Lerp(highlight, t / 0.20f)
			: t < 0.62f ? highlight.Lerp(midTone, (t - 0.20f) / 0.42f)
			: midTone.Lerp(bottomEdge, (t - 0.62f) / 0.38f);
	}

	private static Color GetRubyColor(float t)
	{
		Color topRim = new("71000e");
		Color specular = new("ffd5dd");
		Color rubyRed = new("e40036");
		Color garnetShade = new("430007");
		return t < 0.16f ? topRim.Lerp(specular, t / 0.16f)
			: t < 0.34f ? specular.Lerp(rubyRed, (t - 0.16f) / 0.18f)
			: rubyRed.Lerp(garnetShade, (t - 0.34f) / 0.66f);
	}

	private static float GetCornerInset(int row, int rowCount)
	{
		int distanceFromEdge = Mathf.Min(row, rowCount - 1 - row);
		return distanceFromEdge switch { 0 => 3.0f, 1 => 1.0f, _ => 0.0f };
	}

	private Vector2 GetHitShakeOffset()
	{
		if (_hitShakeElapsed < 0.0f)
			return Vector2.Zero;
		float progress = _hitShakeElapsed / HitShakeDuration;
		float strength = (1.0f - progress) * 2.0f;
		return new Vector2(
			Mathf.Sin(_hitShakeElapsed * 170.0f) * strength,
			Mathf.Cos(_hitShakeElapsed * 223.0f) * strength * 0.65f);
	}
}
