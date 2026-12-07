#nullable enable
using Godot;

/// <summary>Controls the title menu and transitions into the game scene.</summary>
public partial class TitleScreen : Control
{
	private const string GameScenePath = "res://scenes/game/Game.tscn";
	private const float SilenceDb = -80.0f;

	private Button _playButton = null!;
	private Button _settingsButton = null!;
	private Button _quitButton = null!;
	private Control _menuPanel = null!;
	private Control _settingsPanel = null!;
	private HSlider _bgmVolumeSlider = null!;
	private HSlider _sfxVolumeSlider = null!;
	private OptionButton _screenMode = null!;
	private VSlider _shipHue = null!;
	private VSlider _shipSaturation = null!;
	private TextureRect _shipPreview = null!;
	private CheckButton _highlightedEnemies = null!;
	private Button _crtFilterOnButton = null!;
	private Button _crtFilterOffButton = null!;
	private CheckButton _developerModeToggle = null!;
	private MainMenuMusicController _mainMenuMusic = null!;
	private AudioSettings _audioSettings = null!;
	private Parallax2D _farStars = null!;
	private Parallax2D _midStars = null!;
	private Parallax2D _nearStars = null!;
	private bool _transitionStarted;
	private bool _quitArmed;

	// The former shader scrolled each layer at viewport-height * 0.1 * its
	// parallax rate. Keep that motion while the visuals themselves now use the
	// exact same Parallax2D tiles as World.tscn.
	private const float StarScrollMultiplier = 0.10f;

	public override void _Ready()
	{
		_playButton = GetNode<Button>("MenuPanel/Menu/PlayButton");
		_settingsButton = GetNode<Button>("MenuPanel/Menu/SettingsButton");
		_quitButton = GetNode<Button>("MenuPanel/Menu/QuitButton");
		_menuPanel = GetNode<Control>("MenuPanel");
		_settingsPanel = GetNode<Control>("SettingsPanel");
		_bgmVolumeSlider = GetNode<HSlider>("SettingsPanel/Settings/BgmVolumeSlider");
		_sfxVolumeSlider = GetNode<HSlider>("SettingsPanel/Settings/SfxVolumeSlider");
		_screenMode = GetNode<OptionButton>("SettingsPanel/Settings/ScreenModeRow/ScreenMode");
		_shipHue = GetNode<VSlider>("SettingsPanel/Settings/ShipColorRow/Hue");
		_shipSaturation = GetNode<VSlider>("SettingsPanel/Settings/ShipColorRow/Saturation");
		_shipPreview = GetNode<TextureRect>("SettingsPanel/Settings/ShipColorRow/ShipPreview");
		_highlightedEnemies = GetNode<CheckButton>("SettingsPanel/Settings/HighlightedEnemies");
		_crtFilterOnButton = GetNode<Button>("SettingsPanel/Settings/CrtFilterRow/CrtFilterOnButton");
		_crtFilterOffButton = GetNode<Button>("SettingsPanel/Settings/CrtFilterRow/CrtFilterOffButton");
		_developerModeToggle = GetNode<CheckButton>("SettingsPanel/Settings/DevModeRow/DevModeToggle");
		_mainMenuMusic = GetNode<MainMenuMusicController>("MainMenuMusic");
		_audioSettings = GetNode<AudioSettings>("/root/AudioSettings");
		_farStars = GetNode<Parallax2D>("FarStars");
		_midStars = GetNode<Parallax2D>("MidStars");
		_nearStars = GetNode<Parallax2D>("NearStars");

		_playButton.Pressed += OnPlayPressed;
		_settingsButton.Pressed += OpenSettings;
		_quitButton.Pressed += OnQuitPressed;
		GetNode<Button>("SettingsPanel/Settings/BackButton").Pressed += CloseSettings;
		_bgmVolumeSlider.Value = _audioSettings.BgmVolume * 100.0f;
		_sfxVolumeSlider.Value = _audioSettings.SfxVolume * 100.0f;
		_screenMode.AddItem("WINDOWED MODE");
		_screenMode.AddItem("FULLSCREEN MODE");
		_screenMode.AddItem("BORDERLESS WINDOWED MODE");
		ConfigureScreenModePopup();
		_screenMode.Selected = _audioSettings.ScreenMode;
		_shipHue.Value = _audioSettings.ShipHue;
		_shipSaturation.Value = _audioSettings.ShipSaturation;
		_highlightedEnemies.ButtonPressed = _audioSettings.HighlightedEnemies;
		UpdateShipPreview();
		UpdateCrtFilterButtons(_audioSettings.CrtEnabled);
		_bgmVolumeSlider.ValueChanged += OnBgmVolumeChanged;
		_sfxVolumeSlider.ValueChanged += OnSfxVolumeChanged;
		_screenMode.ItemSelected += OnScreenModeSelected;
		_shipHue.ValueChanged += OnShipColorChanged;
		_shipSaturation.ValueChanged += OnShipColorChanged;
		_highlightedEnemies.Toggled += _audioSettings.SetHighlightedEnemies;
		_crtFilterOnButton.Pressed += () => SetCrtFilterEnabled(true);
		_crtFilterOffButton.Pressed += () => SetCrtFilterEnabled(false);
		DeveloperModeController developerTools = GetNode<DeveloperModeController>("/root/DeveloperTools");
		_developerModeToggle.Visible = DeveloperModeController.IsAvailable;
		_developerModeToggle.ButtonPressed = developerTools.Enabled;
		_developerModeToggle.Toggled += developerTools.SetEnabled;
		StartMainMenuMusic();
	}

	public override void _Process(double delta)
	{
		float pixelsPerSecond = GetViewportRect().Size.Y * StarScrollMultiplier;
		_farStars.ScrollOffset += Vector2.Down * pixelsPerSecond * 0.16f * (float)delta;
		_midStars.ScrollOffset += Vector2.Down * pixelsPerSecond * 0.38f * (float)delta;
		_nearStars.ScrollOffset += Vector2.Down * pixelsPerSecond * 0.62f * (float)delta;
	}

	private void StartMainMenuMusic()
	{
		AudioStream? track = _mainMenuMusic.MenuTrack ?? GetFirstMarkedTrack();
		if (track == null)
			return;

		_mainMenuMusic.Stream = track;
		_mainMenuMusic.VolumeDb = SilenceDb;
		_mainMenuMusic.Play();
		if (_mainMenuMusic.FadeInSeconds <= 0.0f)
		{
			_mainMenuMusic.VolumeDb = 0.0f;
			return;
		}
		_mainMenuMusic.CreateTween()
			.SetTrans(Tween.TransitionType.Linear)
			.SetEase(Tween.EaseType.InOut)
			.TweenProperty(_mainMenuMusic, "volume_db", 0.0f, _mainMenuMusic.FadeInSeconds);
	}

	private static AudioStream? GetFirstMarkedTrack()
	{
		PackedScene? gameScene = ResourceLoader.Load<PackedScene>(GameScenePath);
		Node? game = gameScene?.Instantiate();
		DynamicMusicController? music = game?.GetNodeOrNull<DynamicMusicController>("DynamicMusic");
		if (music != null)
		{
			foreach (DynamicMusicTrackPair? pair in music.TrackPairs)
			{
				if (pair?.AlwaysLoadFirst == true)
				{
					AudioStream? track = pair.OutOfCombatTrack ?? pair.CombatTrack;
					game?.QueueFree();
					return track;
				}
			}
		}

		game?.QueueFree();
		return null;
	}

	private void OpenSettings()
	{
		_menuPanel.Hide();
		_settingsPanel.Show();
	}

	private void CloseSettings()
	{
		_settingsPanel.Hide();
		_menuPanel.Show();
	}

	private void OnBgmVolumeChanged(double value)
	{
		_audioSettings.SetBgmVolume((float)value / 100.0f);
	}

	private void OnSfxVolumeChanged(double value)
	{
		_audioSettings.SetSfxVolume((float)value / 100.0f);
	}

	private void SetCrtFilterEnabled(bool enabled)
	{
		_audioSettings.SetCrtEnabled(enabled);
		UpdateCrtFilterButtons(enabled);
	}

	private void UpdateCrtFilterButtons(bool enabled)
	{
		_crtFilterOnButton.ButtonPressed = enabled;
		_crtFilterOffButton.ButtonPressed = !enabled;
		SetCrtButtonOpacity(_crtFilterOnButton, enabled);
		SetCrtButtonOpacity(_crtFilterOffButton, !enabled);
	}

	private static void SetCrtButtonOpacity(Button button, bool selected)
	{
		Color color = new(1.0f, 1.0f, 1.0f, selected ? 1.0f : 0.5f);
		button.AddThemeColorOverride("font_color", color);
		button.AddThemeColorOverride("font_hover_color", color);
		button.AddThemeColorOverride("font_pressed_color", color);
	}

	private void OnScreenModeSelected(long index) => _audioSettings.SetScreenMode((int)index);

	private void ConfigureScreenModePopup()
	{
		// OptionButton creates a separate PopupMenu for its dropdown. Its item
		// font does not inherit the OptionButton's theme overrides automatically.
		PopupMenu popup = _screenMode.GetPopup();
		popup.AddThemeFontOverride("font", _screenMode.GetThemeFont("font"));
		popup.AddThemeFontSizeOverride("font_size", _screenMode.GetThemeFontSize("font_size"));
	}

	private void OnShipColorChanged(double value)
	{
		_audioSettings.SetShipColor((float)_shipHue.Value, (float)_shipSaturation.Value);
		UpdateShipPreview();
	}

	private void UpdateShipPreview()
	{
		if (_shipPreview.Material is ShaderMaterial material)
		{
			material.SetShaderParameter("hue_shift", _audioSettings.ShipHue);
			material.SetShaderParameter("saturation", _audioSettings.ShipSaturation);
		}
	}

	private void OnPlayPressed()
	{
		if (_transitionStarted)
			return;

		_transitionStarted = true;
		_playButton.Disabled = true;
		_quitButton.Disabled = true;
		PreserveMenuMusicForGame();
		StartSceneTransition();
	}

	private void PreserveMenuMusicForGame()
	{
		// The game controller adopts this player only when it is playing the
		// Always Load First pair. Reparenting keeps its playback position and
		// the node-bound linear fade alive through the scene transition.
		if (_mainMenuMusic.Stream != null && _mainMenuMusic.GetParent() == this)
			_mainMenuMusic.Reparent(GetTree().Root);
	}

	private void OnQuitPressed()
	{
		if (_quitArmed)
		{
			GetTree().Quit();
			return;
		}

		_quitArmed = true;
		_quitButton.Text = "ARE YOU SURE?";
		_quitButton.GrabFocus();
	}

	private void StartSceneTransition()
	{
		// Keep the fade overlay on the root viewport so it survives the scene swap.
		var transitionLayer = new CanvasLayer { Layer = 100 };
		var overlay = new ColorRect
		{
			Color = new Color(0, 0, 0, 0),
			MouseFilter = Control.MouseFilterEnum.Ignore
		};
		overlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		transitionLayer.AddChild(overlay);
		GetTree().Root.AddChild(transitionLayer);

		// Use the SceneTree tween so it remains alive after this title-screen node
		// is freed by ChangeSceneToFile.
		var fade = GetTree().CreateTween();
		fade.TweenProperty(overlay, "color:a", 1.0f, 0.45f);
		fade.TweenCallback(Callable.From(() => GetTree().ChangeSceneToFile(GameScenePath)));
		fade.TweenInterval(0.05f);
		fade.TweenProperty(overlay, "color:a", 0.0f, 0.45f);
		fade.TweenCallback(Callable.From(transitionLayer.QueueFree));
	}
}
