# Woodland Passage

Configure which trees, fallen wood and rocks the player, NPCs and enemies can pass through in Silverpine. Small trees, sticks, felled trees and small rocks are passable by default. Medium rocks can be enabled separately. Flying creatures can cross enabled wood and rocks. Changing a setting in game also updates the routes NPCs and enemies are following.

Requires Modding Tools 1.10.0 or newer. Open **Inventory → Mods → Woodland Passage** to configure each obstacle type. The tree setting covers oak, pine, swamp, willow and glowing mushroom trees. Sticks and felled trees share a setting.

If you switch off tree passage while standing under a small tree, you can safely wait or step out. That protection ends when you leave the tile. Other obstacles on the same tile still block movement. Changes during a turn take effect for route planning before the actor's next turn.

With Silverpine closed, extract the release ZIP into the game directory. The plugin DLL belongs in `BepInEx/plugins/WoodlandPassage/`.
