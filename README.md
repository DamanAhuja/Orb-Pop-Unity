# Orb Pop (Unity)

A small touch game made in Unity 6 (6000.2.11f1): glowing orbs float up, tap them before they drift
away. Quick pops in a row build a combo (x2, x3, ...). Five misses and it's over: the game-over screen
shows your score and the high score (saved on the device), with a Restart button.

- **On desktop:** open the folder in Unity Hub, open `Assets/Scenes/Main.unity`, press Play.
- The project's platform is set to **Android**, like a phone game.

**Tests in Olive:** uploading a **raw Unity project** (Assets + ProjectSettings, no web build). The runner
opens it in Unity, switches it to Web and builds it, then it plays in the card with touch. Uses only
built-in Unity features: the old Input Manager (touch + mouse), physics raycasts, IMGUI text and
PlayerPrefs.
