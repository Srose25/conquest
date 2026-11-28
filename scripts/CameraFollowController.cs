#nullable enable
using System;
using Godot;

/// <summary>Centers the camera on its parent while keeping a 1/16-second follow delay.</summary>
public partial class CameraFollowController : Camera2D
{
	private enum FocusPhase { None, PanToBoss, HoldBoss, ReturnToPlayer }

	[Export] public float FollowDelaySeconds { get; set; } = 1.0f / 8.0f;
	[ExportGroup("Boss encounter focus")]
	// The entire Watcher handoff is two seconds: a short reveal, a readable
	// half-second hold, then the smooth return to the player's control view.
	[Export] public float BossPanToTargetSeconds { get; set; } = 0.25f;
	[Export] public float BossHoldSeconds { get; set; } = 0.50f;
	[Export] public float BossReturnSeconds { get; set; } = 1.25f;

	private Node2D _target = null!;
	private Node2D? _focusTarget;
	private FocusPhase _focusPhase;
	private float _focusElapsed;
	private Vector2 _focusStart;
	private Action? _focusCompleted;

	public float BossFocusTotalSeconds => Mathf.Max(0.0f, BossPanToTargetSeconds)
		+ Mathf.Max(0.0f, BossHoldSeconds)
		+ Mathf.Max(0.0f, BossReturnSeconds);

	public override void _Ready()
	{
		ProcessPriority = -100;
		_target = GetParent<Node2D>();
		TopLevel = true;
		Enabled = true;
		GlobalPosition = _target.GlobalPosition;
	}

	public override void _Process(double delta)
	{
		if (!IsInstanceValid(_target))
			return;
		if (_focusPhase != FocusPhase.None)
		{
			ProcessBossFocus((float)delta);
			return;
		}

		float delay = Mathf.Max(0.001f, FollowDelaySeconds);
		// Exponential smoothing gives a stable, frame-rate-independent delay.
		float blend = 1.0f - Mathf.Exp(-(float)delta / delay);
		GlobalPosition = GlobalPosition.Lerp(_target.GlobalPosition, blend);
	}

	/// <summary>
	/// Temporarily takes over the otherwise player-following camera for a boss
	/// reveal. The callback runs only after the camera has returned to the live
	/// player view, so combat/HUD elements can begin without hiding the reveal.
	/// </summary>
	public bool BeginBossFocus(Node2D focusTarget, Action onCompleted)
	{
		if (!IsInstanceValid(focusTarget) || _focusPhase != FocusPhase.None)
			return false;
		_focusTarget = focusTarget;
		_focusCompleted = onCompleted;
		_focusPhase = FocusPhase.PanToBoss;
		_focusElapsed = 0.0f;
		_focusStart = GlobalPosition;
		return true;
	}

	public void CancelBossFocus(Node2D focusTarget)
	{
		if (_focusTarget != focusTarget)
			return;
		_focusTarget = null;
		_focusCompleted = null;
		_focusPhase = FocusPhase.None;
		_focusElapsed = 0.0f;
	}

	private void ProcessBossFocus(float delta)
	{
		if (!IsInstanceValid(_focusTarget))
		{
			FinishBossFocus();
			return;
		}
		_focusElapsed += delta;
		switch (_focusPhase)
		{
			case FocusPhase.PanToBoss:
				GlobalPosition = _focusStart.Lerp(_focusTarget!.GlobalPosition, SmoothFocusProgress(_focusElapsed, BossPanToTargetSeconds));
				if (_focusElapsed >= Mathf.Max(0.0f, BossPanToTargetSeconds))
				{
					GlobalPosition = _focusTarget.GlobalPosition;
					_focusPhase = FocusPhase.HoldBoss;
					_focusElapsed = 0.0f;
				}
				break;
			case FocusPhase.HoldBoss:
				GlobalPosition = _focusTarget!.GlobalPosition;
				if (_focusElapsed >= Mathf.Max(0.0f, BossHoldSeconds))
				{
					_focusStart = GlobalPosition;
					_focusPhase = FocusPhase.ReturnToPlayer;
					_focusElapsed = 0.0f;
				}
				break;
			case FocusPhase.ReturnToPlayer:
				GlobalPosition = _focusStart.Lerp(_target.GlobalPosition, SmoothFocusProgress(_focusElapsed, BossReturnSeconds));
				if (_focusElapsed >= Mathf.Max(0.0f, BossReturnSeconds))
				{
					GlobalPosition = _target.GlobalPosition;
					FinishBossFocus();
				}
				break;
		}
	}

	private static float SmoothFocusProgress(float elapsed, float duration)
	{
		float t = duration <= 0.0f ? 1.0f : Mathf.Clamp(elapsed / duration, 0.0f, 1.0f);
		return t * t * (3.0f - 2.0f * t);
	}

	private void FinishBossFocus()
	{
		Action? callback = _focusCompleted;
		_focusTarget = null;
		_focusCompleted = null;
		_focusPhase = FocusPhase.None;
		_focusElapsed = 0.0f;
		callback?.Invoke();
	}
}
