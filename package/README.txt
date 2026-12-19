VRoid Zeepkist  -  play Zeepkist as your own VRoid avatar
=========================================================

INSTALL (Steam version, Windows)
--------------------------------
  1. In Steam: right-click Zeepkist -> Manage -> Browse local files. A folder opens
     (it contains Zeepkist.exe).
  2. Open this zip and drag EVERYTHING in it into that folder. If Windows asks,
     choose "Replace the files in the destination".
       - "VRoidZeepkist-x.y.z-with-BepInEx.zip" also contains BepInEx (the standard
         Unity mod loader). Use it if you have never installed Zeepkist mods before.
       - "VRoidZeepkist-x.y.z.zip" is the mod alone, for when you already use mods
         (BepInEx / Modkist / ZeepSDK).
  3. Copy your avatar's .vrm file into   Zeepkist\VRoidZeepkist\Avatars
  4. Start Zeepkist. Press F8 in game to open the VRoid Zeepkist menu.

That's it - no command prompt, no extra tools.

USING IT
--------
  F8 opens the menu (works anywhere, also while driving):
    Mode      Off / Seated / On Foot
                Seated  = your avatar sits in the soapbox, copying the normal
                          character's arm, head and crash (ragdoll) movement.
                On Foot = the soapbox is hidden and your avatar walks / runs
                          along with it, using Mixamo animations you provide
                          (see VRoidZeepkist\Animations\README.txt).
    Avatar    pick any .vrm from the Avatars folder.
    Height    the avatar keeps its own proportions and is scaled so it is as
              tall as the default Zeepkist character. The slider multiplies that.
    Hair & clothes physics, blinking, flat shading toggles.

MULTIPLAYER
-----------
  Everything is client side and visual only. The mod never changes physics,
  hitboxes, inputs or anything sent to the server. Other players keep seeing
  the normal Zeepkist character (and you see theirs unchanged). Ghosts and
  replays are untouched.

UNINSTALL
---------
  Delete  Zeepkist\BepInEx\plugins\VRoidZeepkist  (and the Zeepkist\VRoidZeepkist folder
  if you don't want to keep your avatars). To remove all mods, also delete winhttp.dll.

TROUBLESHOOTING
---------------
  - Nothing happens on F8: check that Zeepkist\BepInEx\LogOutput.log exists after
    starting the game. If not, BepInEx is not installed: use the "-with-BepInEx" zip.
  - Problems loading an avatar or animation are shown in the F8 menu and written to
    Zeepkist\BepInEx\LogOutput.log.
  - Advanced settings (seat offset, arm reach, walk/run speeds, menu key) are in
    Zeepkist\BepInEx\config\com.vroidzeepkist.avatar.cfg
