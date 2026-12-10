# Conquest

Conquest is a small roguelike shoot-'em-up inspired by the arcade game *Asteroids*. The player pilots a ship through a generated map, destroys entities, collects resources, and becomes stronger as the difficulty increases.

## Team

* Stockton Rose
* Dallen Hansen
* Steven Balibuno

## Requirements

### Map and Objects

* A map generates when starting a new game.
* The map builds non-active entities during generation.
* The map builds active entities during generation.
* Non-active entities do not move or attack.
* Non-active entities drop resources that are useful to the player.

### Playable and Non-Playable Characters

* The main character moves with WASD.
* The cursor moves with the mouse.
* Bullets follow the cursor's trajectory.
* Bullets despawn after leaving the camera's view.
* The main character rotates toward the cursor.
* Active entities move and attack.
* Active entities drop more resources than non-active entities.

### Camera and Game-Loop Scaling

* Active and non-active entities are drawn when they enter the camera's view.
* The camera has two components: the visible window and a larger sensor. The sensor checks which entities need to be drawn or removed, and both follow the player's movement around the map.
* When enough resources have been gathered, the game pauses, awards a random buff, increases the game level, and increases the difficulty.
* Higher levels reduce enemy spawn times, making the game gradually more difficult.

## Instructions for Build and Use

### Development setup and Debug mode

1. Download and install the **Godot .NET version** for Godot 4.7 or a compatible 4.7.x release from the [Godot download page](https://godotengine.org/download/archive/). The standard Godot editor will not load this C# project.
2. Clone or download this repository and open the project folder in Godot.
3. In the Godot project manager, select **Import** and choose `project.godot`.
4. Open the imported project in the Godot .NET editor. Allow the project to finish importing its C# scripts and resources.
5. Press **F6** to run the current scene, or press **F5** to run the project from its configured main scene.
6. Use **WASD** to move, aim with the mouse, and fire using the configured fire input.

If the project does not build, verify that the Godot editor is the .NET build and that the required .NET SDK/runtime for Godot 4.7 is installed. The project targets .NET 8 for desktop builds.

### Creating a Windows executable

1. Open the project in the Godot .NET editor and let C# compilation and resource importing finish.
2. Select **Project > Export**.
3. Choose the **Windows Standalone** preset. This preset is already configured in `export_presets.cfg`.
4. Set the output path if needed. The default output is `builds/Conquest.exe`.
5. Click **Export Project**. Godot creates the Windows executable and embeds the project data in the exported build.
6. Run `Conquest.exe` from the `builds` folder. Keep the generated files beside the executable so the game can load correctly.

The Windows preset is configured for 64-bit desktop builds and includes all project resources. For a development build with debug symbols, use **Export Project** while the editor is in its normal debug/development workflow; for a release distribution, use Godot's release export option when available.

### Instructions for using the software

1. Start a new game from the title screen.
2. Move the player ship with **W**, **A**, **S**, and **D**.
3. Aim with the mouse cursor and fire at entities.
4. Destroy or mine entities to collect resource drops.
5. Collect enough resources to trigger a level-up and receive a random buff.
6. Continue surviving as enemy spawning and difficulty scale with each level.

## Development Environment

To recreate the development environment, install the following software:

* Godot Engine **4.7.x .NET** edition
* .NET SDK/runtime compatible with Godot 4.7; the project targets **.NET 8** for desktop
* A Windows 64-bit environment for the configured Windows export
* Git, if cloning the repository from source control

The project uses C# scripts and Godot scenes. The main scene is `scenes/TitleScreen.tscn`, and the Windows export preset writes to `builds/Conquest.exe` by default.

## Useful Websites to Learn More

* [Godot Engine download archive](https://godotengine.org/download/archive/)
* [Godot .NET documentation](https://docs.godotengine.org/en/stable/tutorials/scripting/c_sharp/index.html)
* [Godot exporting projects](https://docs.godotengine.org/en/stable/tutorials/export/index.html)
* [Godot project documentation](https://docs.godotengine.org/en/stable/getting_started/step_by_step/index.html)

## Future Work

The following items remain as possible improvements or decisions for future development:

* [ ] Define the complete set of resource types and level-up thresholds.
* [ ] Expand the random buff system with additional player upgrades.
* [ ] Balance enemy spawn rates, enemy strength, and resource rewards across levels.
* [ ] Profile entity counts and add pooling or more advanced chunk streaming if needed.
* [ ] Add more enemy and boss types.
* [ ] Add additional export targets beyond the current Windows desktop build.
