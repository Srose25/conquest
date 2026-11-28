#nullable enable
using Godot;

/// <summary>
/// Add this as a child of a boss scene and assign that boss's own
/// DynamicMusicBossTheme resource. The boss can then call BeginBossMusic when
/// its encounter starts and EndBossMusic when it is defeated or abandoned.
/// This is a direct resource reference, never a name or array-index lookup.
/// </summary>
[GlobalClass]
public partial class BossMusicBinding : Node
{
	[Export] public DynamicMusicBossTheme? BossTheme { get; set; }
	[Export] public bool StartImmediatelyAfterFade { get; set; }
	[Export] public bool EndImmediately { get; set; }
	[Export(PropertyHint.Range, "0,10,0.01")] public float ImmediateFadeOutSeconds { get; set; } = 0.25f;
	[Export(PropertyHint.Range, "0,20,0.01")] public float ReturnCrossfadeSeconds { get; set; } = 5.0f;
	// Silence held after normal music has completely faded and before this boss
	// score begins. It is intentionally separate from ImmediateFadeOutSeconds.
	[Export(PropertyHint.Range, "0,20,0.01")] public float ImmediateStartDelaySeconds { get; set; }

	public void BeginBossMusic(float startDelayOverrideSeconds = -1.0f)
	{
		if (BossTheme?.Track == null)
			return;
		DynamicMusicController? music = GetTree().GetFirstNodeInGroup("dynamic_music") as DynamicMusicController;
		if (StartImmediatelyAfterFade)
			music?.RequestBossThemeImmediately(
				BossTheme,
				ImmediateFadeOutSeconds,
				startDelayOverrideSeconds >= 0.0f ? startDelayOverrideSeconds : ImmediateStartDelaySeconds);
		else
			music?.RequestBossTheme(BossTheme);
	}

	public void EndBossMusic()
	{
		DynamicMusicController? music = GetTree().GetFirstNodeInGroup("dynamic_music") as DynamicMusicController;
		if (EndImmediately)
			// "Immediate" means the return begins as soon as this boss is gone;
			// it does not mean abruptly cutting the boss score. The outgoing boss
			// and incoming exploration tracks stay audible throughout this fade.
			music?.EndBossThemeWithCrossfade(ReturnCrossfadeSeconds);
		else
			music?.EndBossTheme();
	}
}
