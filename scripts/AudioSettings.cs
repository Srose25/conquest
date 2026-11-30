#nullable enable
using Godot;

/// <summary>Persists and applies the player-facing BGM and SFX volume settings.</summary>
public partial class AudioSettings : Node
{
	public const float DefaultVolume = 0.5f;
	private const string SettingsPath = "user://settings.cfg";
	private const string SettingsSection = "audio";
	private const string GraphicsSettingsSection = "graphics";
	private const string BgmKey = "bgm_volume";
	private const string SfxKey = "sfx_volume";
	private const string CrtFilterKey = "crt_filter_enabled";
	private const string ScreenModeKey = "screen_mode";
	private const string ShipHueKey = "ship_hue";
	private const string ShipSaturationKey = "ship_saturation";
	private const string HighlightedEnemiesKey = "highlighted_enemies";
	private const string GraphicsSettingsVersionKey = "settings_version";
	// Version 2 establishes the CRT filter as opt-in. The first load after this
	// change resets the old experimental default, then preserves the player's
	// choice normally from that point onward.
	private const int GraphicsSettingsVersion = 3;
	private const string BgmBusName = "BGM";
	private const string SfxBusName = "SFX";

	private readonly ConfigFile _settingsFile = new();
	public float BgmVolume { get; private set; } = DefaultVolume;
	public float SfxVolume { get; private set; } = DefaultVolume;
	public bool CrtEnabled { get; private set; }
	// 0 = windowed, 1 = fullscreen, 2 = borderless windowed.
	public int ScreenMode { get; private set; }
	public float ShipHue { get; private set; }
	public float ShipSaturation { get; private set; } = 1.0f;
	public bool HighlightedEnemies { get; private set; }

	public override void _Ready()
	{
		Load();
		CallDeferred(MethodName.ApplyVolumes);
	}

	public void SetBgmVolume(float value)
	{
		BgmVolume = Mathf.Clamp(value, 0.0f, 1.0f);
		ApplyBusVolume(BgmBusName, BgmVolume);
		Save();
	}

	public void SetSfxVolume(float value)
	{
		SfxVolume = Mathf.Clamp(value, 0.0f, 1.0f);
		ApplyBusVolume(SfxBusName, SfxVolume);
		Save();
	}

	public void SetCrtEnabled(bool enabled)
	{
		CrtEnabled = enabled;
		Save();
	}

	public void SetScreenMode(int mode)
	{
		ScreenMode = Mathf.Clamp(mode, 0, 2);
		ApplyScreenMode();
		Save();
	}

	public void SetShipColor(float hue, float saturation)
	{
		ShipHue = Mathf.PosMod(hue, 1.0f);
		ShipSaturation = Mathf.Clamp(saturation, 0.0f, 2.0f);
		Save();
	}

	public void SetHighlightedEnemies(bool enabled)
	{
		HighlightedEnemies = enabled;
		Save();
	}

	private void Load()
	{
		if (_settingsFile.Load(SettingsPath) != Error.Ok)
			return;
		BgmVolume = Mathf.Clamp(_settingsFile.GetValue(SettingsSection, BgmKey, DefaultVolume).AsSingle(), 0.0f, 1.0f);
		SfxVolume = Mathf.Clamp(_settingsFile.GetValue(SettingsSection, SfxKey, DefaultVolume).AsSingle(), 0.0f, 1.0f);
		ShipHue = Mathf.PosMod(_settingsFile.GetValue(GraphicsSettingsSection, ShipHueKey, 0.0f).AsSingle(), 1.0f);
		ShipSaturation = Mathf.Clamp(_settingsFile.GetValue(GraphicsSettingsSection, ShipSaturationKey, 1.0f).AsSingle(), 0.0f, 2.0f);
		HighlightedEnemies = _settingsFile.GetValue(GraphicsSettingsSection, HighlightedEnemiesKey, false).AsBool();
		ScreenMode = Mathf.Clamp(_settingsFile.GetValue(GraphicsSettingsSection, ScreenModeKey, 0).AsInt32(), 0, 2);

		int graphicsVersion = _settingsFile
			.GetValue(GraphicsSettingsSection, GraphicsSettingsVersionKey, 0)
			.AsInt32();
		if (graphicsVersion < GraphicsSettingsVersion)
		{
			CrtEnabled = false;
			_settingsFile.SetValue(GraphicsSettingsSection, CrtFilterKey, false);
			_settingsFile.SetValue(GraphicsSettingsSection, GraphicsSettingsVersionKey, GraphicsSettingsVersion);
			_settingsFile.Save(SettingsPath);
			return;
		}

		CrtEnabled = _settingsFile.GetValue(GraphicsSettingsSection, CrtFilterKey, false).AsBool();
		ApplyScreenMode();
	}

	private void Save()
	{
		_settingsFile.SetValue(SettingsSection, BgmKey, BgmVolume);
		_settingsFile.SetValue(SettingsSection, SfxKey, SfxVolume);
		_settingsFile.SetValue(GraphicsSettingsSection, CrtFilterKey, CrtEnabled);
		_settingsFile.SetValue(GraphicsSettingsSection, ScreenModeKey, ScreenMode);
		_settingsFile.SetValue(GraphicsSettingsSection, ShipHueKey, ShipHue);
		_settingsFile.SetValue(GraphicsSettingsSection, ShipSaturationKey, ShipSaturation);
		_settingsFile.SetValue(GraphicsSettingsSection, HighlightedEnemiesKey, HighlightedEnemies);
		_settingsFile.SetValue(GraphicsSettingsSection, GraphicsSettingsVersionKey, GraphicsSettingsVersion);
		_settingsFile.Save(SettingsPath);
	}

	private void ApplyVolumes()
	{
		ApplyBusVolume(BgmBusName, BgmVolume);
		ApplyBusVolume(SfxBusName, SfxVolume);
	}

	private void ApplyScreenMode()
	{
		bool fullscreen = ScreenMode == 1;
		DisplayServer.WindowSetMode(fullscreen ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed);
		DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.Borderless, ScreenMode == 2);
	}

	private static void ApplyBusVolume(string busName, float volume)
	{
		int busIndex = AudioServer.GetBusIndex(busName);
		if (busIndex < 0)
			return;
		AudioServer.SetBusMute(busIndex, volume <= 0.0001f);
		AudioServer.SetBusVolumeDb(busIndex, volume <= 0.0001f ? -80.0f : Mathf.LinearToDb(volume));
	}
}
