using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;

// Orb Pop: glowing orbs float up from the bottom. Tap them before they drift away.
// Five misses and it's over; your best score is saved. Made for touch screens; a mouse works too.
//
// Everything (meshes, textures, sounds) is generated in code, and only built-in pieces that survive
// a web build are used: no colliders or physics (web builds strip them), and only the Sprites/Default
// shader (the Standard shader is left out of the build when no scene material uses it).
public class OrbGame : MonoBehaviour
{
    // Settings Olive finds by itself for remixes (no olive.json entry needed).
    [Range(0.5f, 2f)] public float orbSize = 1f;
    public string gameOverText = "Game over";

    enum State { Title, Playing, Over }

    class Orb { public Transform t; public int color; public bool bomb; public float size, age, phase, x0, speed, sway, swayRate; }
    class Bit { public Transform t; public Renderer r; public Material m; public Vector3 v; public Color c; public float age, life, size, grow; public bool expand; }
    class Floater { public Vector3 at; public string text; public Color c; public float age; }

    // Remix knobs (olive.json): Olive serves the values as olive-knobs.json next to the page. Missing
    // fields keep these defaults, so the game plays the same when it isn't remixed or runs elsewhere.
    [System.Serializable]
    class Knobs
    {
        public string title = "Pop the orbs before they drift away";
        public string colour = "#a6db5c";
        public bool rainbow = true;
        public float speed = 1;
        public int lives = 5;
    }
    Knobs knobs = new Knobs();

    static readonly Color[] Rainbow =
    {
        new Color(0.65f, 0.86f, 0.36f), new Color(0.42f, 0.66f, 1f), new Color(0.78f, 0.57f, 0.95f),
        new Color(0.98f, 0.78f, 0.31f), new Color(1f, 0.45f, 0.55f), new Color(0.35f, 0.9f, 0.85f),
    };
    Color[] Palette = Rainbow;
    static readonly Color Pink = new Color(1f, 0.45f, 0.6f), Gold = new Color(1f, 0.84f, 0.35f), BombRed = new Color(1f, 0.28f, 0.22f);
    int MaxLives => Mathf.Clamp(knobs.lives, 1, 9);
    const float ComboWindow = 0.9f;

    Camera cam;
    Vector3 camHome;
    Shader shader;
    Mesh quad;
    Texture2D[] orbTex;
    Texture2D bombTex, lifeTex, dotTex, ringTex, bgTex, vignette, buttonTex, panelTex;
    Transform bg;
    readonly List<Orb> orbs = new List<Orb>();
    readonly List<Bit> bits = new List<Bit>(), spare = new List<Bit>();
    readonly List<Floater> floaters = new List<Floater>();
    readonly List<(Transform t, float speed)> dust = new List<(Transform, float)>();

    State state = State.Title;
    int score, best, lives, popped, combo;
    bool newBest;
    float playTime, spawnIn, lastPop = -9, shake, flash, overAt, lifeLostAt = -9, scorePunch, lastSpawnX = 0.5f;

    AudioSource[] voices;
    int voice;
    AudioClip sPop, sMiss, sOver, sBest, sBomb;

    GUIStyle big, mid, small, button;

    // ---------------------------------------------------------------- setup

    void Start()
    {
        Application.targetFrameRate = 60;
        cam = Camera.main;
        camHome = cam.transform.position;
        best = PlayerPrefs.GetInt("best", 0);
        shader = Shader.Find("Sprites/Default");
        quad = QuadMesh();

        MakeOrbTextures();
        StartCoroutine(LoadKnobs());
        lifeTex = OrbTexture(Pink);
        bombTex = BombTexture();
        dotTex = DotTexture();
        ringTex = RingTexture();
        bgTex = BackgroundTexture();
        vignette = VignetteTexture();
        buttonTex = RoundedTexture(new Color(1f, 1f, 1f));
        panelTex = RoundedTexture(new Color(0.08f, 0.06f, 0.16f, 0.82f));

        bg = Quad("Background", bgTex, -10).transform;
        for (int i = 0; i < 32; i++) MakeDust(true);

        voices = new AudioSource[6];
        for (int i = 0; i < voices.Length; i++) { voices[i] = gameObject.AddComponent<AudioSource>(); voices[i].playOnAwake = false; }
        MakeSounds();
    }

    // ---------------------------------------------------------------- loop

    void Update()
    {
        float dt = Mathf.Min(Time.deltaTime, 0.05f);

        foreach (var tap in Taps())
        {
            if (state == State.Over) break;           // only the Restart button restarts
            Vector3 at = cam.ScreenToWorldPoint(new Vector3(tap.x, tap.y, -camHome.z));
            Orb hit = null;
            float nearest = float.MaxValue;
            foreach (var o in orbs)
            {
                // Orbs get a small margin for fingers; bombs only count a tap that's clearly on them,
                // and when a tap touches both, the orb wins.
                float d = Vector2.Distance(at, o.t.position);
                float reach = o.bomb ? o.size * 0.42f : o.size * 0.5f + 0.08f;
                float rank = d + (o.bomb ? 0.5f : 0);
                if (d <= reach && rank < nearest) { nearest = rank; hit = o; }
            }
            if (state == State.Title) { if (hit != null) Pop(hit, false); StartGame(); break; }
            if (hit == null) { if (combo > 0) BreakCombo(at); }   // tapping empty space breaks the combo
            else if (hit.bomb) HitBomb(hit);
            else Pop(hit, true);
        }

        // Spawning: ambient orbs on the title screen, the real game while playing.
        // Difficulty rises with time played and doesn't level off until it's very hard:
        // about 1.4 orbs a second at the start, 2.4 at one minute, 5 at two minutes, and faster ones.
        if (state == State.Playing) playTime += dt;
        spawnIn -= dt;
        if (spawnIn <= 0 && state != State.Over)
        {
            Spawn();
            if (state == State.Playing && playTime > 25 && Random.value < Mathf.Min(0.45f, (playTime - 25) / 150)) Spawn();
            spawnIn = (state == State.Playing ? Mathf.Max(0.2f, 0.72f * Mathf.Exp(-playTime / 80)) : 0.9f) / knobs.speed;
        }

        float speed = (state == State.Playing ? Mathf.Min(9f, 1.6f + playTime * 0.045f) : 0.8f) * knobs.speed;
        float top = World(0, 1).y;
        for (int i = orbs.Count - 1; i >= 0; i--)
        {
            var o = orbs[i];
            o.age += dt;
            var p = o.t.position;
            p.y += speed * o.speed * dt;
            p.x = o.x0 + Mathf.Sin(o.age * o.swayRate + o.phase) * o.sway;
            o.t.position = p;
            // Pop in with a little overshoot, then breathe gently.
            float grow = EaseOutBack(Mathf.Clamp01(o.age / 0.25f));
            float pulse = o.bomb ? Mathf.Sin(o.age * 9) * 0.06f : Mathf.Sin(o.age * 5 + o.phase) * 0.035f;
            o.t.localScale = Vector3.one * o.size * 1.4f * grow * (1 + pulse);
            if (p.y > top + o.size * 0.7f)
            {
                orbs.RemoveAt(i);
                Destroy(o.t.gameObject);
                if (state == State.Playing && !o.bomb) LoseLife(new Vector3(p.x, top - 0.6f, 0), "Miss");
            }
        }

        UpdateBits(dt);
        for (int i = floaters.Count - 1; i >= 0; i--)
        {
            floaters[i].age += dt;
            floaters[i].at += Vector3.up * 1.2f * dt;
            if (floaters[i].age > 0.8f) floaters.RemoveAt(i);
        }
        UpdateBackground(dt);

        shake *= Mathf.Exp(-dt * 9);
        flash = Mathf.Max(0, flash - dt * 2.5f);
        scorePunch = Mathf.Max(0, scorePunch - dt * 5);
        cam.transform.position = camHome + (Vector3)(Random.insideUnitCircle * shake);
    }

    void MakeOrbTextures()
    {
        Palette = Rainbow;
        if (!knobs.rainbow && ColorUtility.TryParseHtmlString(knobs.colour, out var c)) Palette = new[] { c };
        orbTex = new Texture2D[Palette.Length];
        for (int i = 0; i < Palette.Length; i++) orbTex[i] = OrbTexture(Palette[i]);
    }

    // Reads olive-knobs.json from next to the page (web builds on Olive). Anywhere else it's simply not there.
    IEnumerator LoadKnobs()
    {
        if (Application.platform != RuntimePlatform.WebGLPlayer || string.IsNullOrEmpty(Application.absoluteURL)) yield break;
        var url = new System.Uri(new System.Uri(Application.absoluteURL), "olive-knobs.json").ToString();
        using (var req = UnityWebRequest.Get(url))
        {
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success) yield break;
            try { JsonUtility.FromJsonOverwrite(req.downloadHandler.text, knobs); }
            catch (System.Exception) { yield break; }
        }
        knobs.speed = Mathf.Clamp(knobs.speed, 0.5f, 2f);
        MakeOrbTextures();
        // Orbs already on the title screen take the new colours too.
        foreach (var o in orbs)
        {
            if (o.bomb) continue;
            o.color %= Palette.Length;
            o.t.GetComponent<Renderer>().material.mainTexture = orbTex[o.color];
        }
    }

    // Touches on a phone, clicks on a computer.
    IEnumerable<Vector2> Taps()
    {
        if (Input.touchCount > 0)
        {
            foreach (var t in Input.touches)
                if (t.phase == TouchPhase.Began) yield return t.position;
        }
        else if (Input.GetMouseButtonDown(0))
            yield return Input.mousePosition;
    }

    // ---------------------------------------------------------------- game

    void StartGame()
    {
        foreach (var o in orbs) { Burst(o, false); Destroy(o.t.gameObject); }
        orbs.Clear();
        score = popped = combo = 0;
        playTime = 0;
        lives = MaxLives;
        newBest = false;
        spawnIn = 0.6f;
        state = State.Playing;
    }

    void Spawn()
    {
        float x = Random.Range(0.12f, 0.88f);
        for (int tries = 0; tries < 3 && Mathf.Abs(x - lastSpawnX) < 0.18f; tries++) x = Random.Range(0.12f, 0.88f);
        lastSpawnX = x;

        bool playing = state == State.Playing;
        float hard = playing ? Mathf.Clamp01(playTime / 150) : 0;   // 0 at the start, 1 after two and a half minutes
        var o = new Orb
        {
            size = Random.Range(1.0f, 1.45f) * Mathf.Lerp(1, 0.62f, hard) * Mathf.Clamp(orbSize, 0.3f, 3f),
            phase = Random.Range(0f, 6.3f),
            color = Random.Range(0, Palette.Length),
            speed = playing ? Random.Range(0.85f, 1.15f + hard * 0.35f) : 1,
            sway = Random.Range(0.12f, 0.22f + hard * 0.7f),
            swayRate = Random.Range(1.4f, 1.8f + hard * 1.6f),
            bomb = playing && playTime > 12 && Random.value < Mathf.Min(0.25f, 0.08f + (playTime - 12) * 0.0015f),
        };
        if (o.bomb) o.speed *= 0.85f;
        o.t = Quad(o.bomb ? "Bomb" : "Orb", o.bomb ? bombTex : orbTex[o.color], 0).transform;
        o.t.position = World(x, 0) + Vector3.down * o.size * 0.6f;
        o.x0 = o.t.position.x;
        o.t.localScale = Vector3.zero;
        orbs.Add(o);
    }

    void Pop(Orb o, bool scores)
    {
        orbs.Remove(o);
        Burst(o, true);
        Destroy(o.t.gameObject);
        if (!scores) { Play(sPop, 1f, 0.5f); return; }

        combo = Time.time - lastPop < ComboWindow ? combo + 1 : 1;
        lastPop = Time.time;
        int mult = Mathf.Min(3, 1 + (combo - 1) / 8);  // x2 after 9 quick pops, x3 after 17
        score += mult;
        popped++;
        scorePunch = 1;
        Play(sPop, 1f + Mathf.Min(combo, 12) * 0.045f, 0.6f);
        floaters.Add(new Floater { at = o.t.position, text = mult > 1 ? $"+{mult}" : "+1", c = mult > 1 ? Gold : Color.white });
        if (!newBest && best > 0 && score > best) { newBest = true; Play(sBest, 1, 0.5f); floaters.Add(new Floater { at = o.t.position + Vector3.up * 0.6f, text = "New best!", c = Gold }); }
    }

    void LoseLife(Vector3 at, string why)
    {
        lives--;
        combo = 0;
        lifeLostAt = Time.time;
        shake = Mathf.Max(shake, 0.18f);
        flash = 0.45f;
        Play(sMiss, 1, 0.6f);
        floaters.Add(new Floater { at = at, text = why, c = new Color(1f, 0.45f, 0.45f) });
        if (lives <= 0) GameOver();
    }

    void HitBomb(Orb o)
    {
        Vector3 at = o.t.position;
        orbs.Remove(o);
        Burst(o, true);
        Destroy(o.t.gameObject);
        Play(sBomb, 1, 0.8f);
        LoseLife(at, "Bomb!");
        shake = 0.4f;
        flash = 0.7f;
    }

    void BreakCombo(Vector3 at)
    {
        if (combo >= 3) floaters.Add(new Floater { at = at, text = "Combo lost", c = new Color(1, 1, 1, 0.6f) });
        combo = 0;
    }

    void GameOver()
    {
        state = State.Over;
        overAt = Time.time;
        if (score > best) { best = score; newBest = true; PlayerPrefs.SetInt("best", best); PlayerPrefs.Save(); }
        else newBest = false;
        foreach (var o in orbs) { Burst(o, false); Destroy(o.t.gameObject); }
        orbs.Clear();
        shake = 0.3f;
        Play(sOver, 1, 0.6f);
    }

    // ---------------------------------------------------------------- effects

    void Burst(Orb o, bool full)
    {
        Vector3 at = o.t.position;
        Color c = o.bomb ? BombRed : Palette[o.color];
        int n = full ? (o.bomb ? 22 : 12) : 6;
        for (int i = 0; i < n; i++)
        {
            float a = Random.Range(0f, Mathf.PI * 2);
            var b = GetBit(dotTex, 2);
            b.t.position = at + new Vector3(Mathf.Cos(a), Mathf.Sin(a)) * o.size * 0.3f;
            b.v = new Vector3(Mathf.Cos(a), Mathf.Sin(a)) * Random.Range(2.5f, 6f) * o.size;
            b.c = Color.Lerp(c, Color.white, Random.Range(0f, 0.5f));
            b.size = Random.Range(0.15f, 0.32f) * o.size;
            b.life = Random.Range(0.35f, 0.6f);
        }
        var ring = GetBit(ringTex, 1);
        ring.t.position = at;
        ring.expand = true; ring.c = c; ring.size = o.size * 0.9f; ring.grow = 1.4f; ring.life = 0.35f;

        if (!full) return;
        var flashBit = GetBit(o.bomb ? bombTex : orbTex[o.color], 1);
        flashBit.t.position = at;
        flashBit.expand = true; flashBit.c = Color.white; flashBit.size = o.size * 1.4f; flashBit.grow = 0.5f; flashBit.life = 0.14f;
    }

    Bit GetBit(Texture2D tex, int order)
    {
        Bit b;
        if (spare.Count > 0) { b = spare[spare.Count - 1]; spare.RemoveAt(spare.Count - 1); b.t.gameObject.SetActive(true); }
        else
        {
            var go = Quad("Bit", tex, order);
            b = new Bit { t = go.transform, r = go.GetComponent<Renderer>() };
            b.m = b.r.material;
        }
        b.m.mainTexture = tex;
        b.r.sortingOrder = order;
        b.age = 0; b.expand = false; b.v = Vector3.zero;
        bits.Add(b);
        return b;
    }

    void UpdateBits(float dt)
    {
        for (int i = bits.Count - 1; i >= 0; i--)
        {
            var b = bits[i];
            b.age += dt;
            float k = b.age / b.life;
            if (k >= 1) { b.t.gameObject.SetActive(false); bits.RemoveAt(i); spare.Add(b); continue; }
            Color c = b.c;
            if (b.expand)
            {
                b.t.localScale = Vector3.one * b.size * (1 + b.grow * (1 - (1 - k) * (1 - k)));
                c.a *= (1 - k) * (1 - k);
            }
            else
            {
                b.t.position += b.v * dt;
                b.v *= Mathf.Exp(-dt * 4);
                b.v.y -= 3 * dt;
                b.t.localScale = Vector3.one * b.size * (1 - k * 0.6f);
                c.a *= 1 - k;
            }
            b.m.color = c;
        }
    }

    void MakeDust(bool anywhere)
    {
        var t = Quad("Dust", dotTex, -5).transform;
        float s = Random.Range(0.05f, 0.16f);
        t.localScale = Vector3.one * s;
        t.GetComponent<Renderer>().material.color = new Color(0.8f, 0.75f, 1f, Random.Range(0.08f, 0.25f));
        t.position = WorldAt(Random.value, anywhere ? Random.value : -0.02f, 6);
        dust.Add((t, Random.Range(0.12f, 0.4f)));
    }

    void UpdateBackground(float dt)
    {
        // Stretch the gradient over whatever the screen shape is.
        Vector3 lo = WorldAt(0, 0, 12), hi = WorldAt(1, 1, 12);
        bg.position = (lo + hi) / 2;
        bg.localScale = new Vector3((hi.x - lo.x) * 1.15f, (hi.y - lo.y) * 1.15f, 1);

        float topY = WorldAt(0, 1.03f, 6).y;
        for (int i = 0; i < dust.Count; i++)
        {
            var (t, speed) = dust[i];
            t.position += Vector3.up * speed * dt;
            if (t.position.y > topY) t.position = WorldAt(Random.value, -0.02f, 6);
        }
    }

    void Play(AudioClip clip, float pitch, float volume)
    {
        var v = voices[voice];
        voice = (voice + 1) % voices.Length;
        v.pitch = pitch;
        v.PlayOneShot(clip, volume);
    }

    // ---------------------------------------------------------------- HUD

    void OnGUI()
    {
        float unit = Mathf.Min(Screen.height / 20f, Screen.width / 11f);
        float top = Screen.height - Screen.safeArea.yMax + unit * 0.4f;
        Styles(unit);

        // Red edge flash when an orb gets away.
        if (flash > 0) { GUI.color = new Color(1f, 0.2f, 0.25f, flash); GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), vignette); }
        GUI.color = Color.white;

        foreach (var f in floaters)
        {
            Vector3 s = cam.WorldToScreenPoint(f.at);
            var c = f.c; c.a = 1 - f.age / 0.8f;
            Text(new Rect(s.x - unit * 4, Screen.height - s.y - unit * 0.5f, unit * 8, unit), f.text, mid, c);
        }

        if (state == State.Title)
        {
            Text(new Rect(0, Screen.height * 0.26f, Screen.width, unit * 2.2f), "Orb Pop", Scaled(big, 1.5f), Color.white);
            Text(new Rect(0, Screen.height * 0.26f + unit * 2.3f, Screen.width, unit), knobs.title, small, new Color(1, 1, 1, 0.75f));
            Text(new Rect(0, Screen.height * 0.26f + unit * 3.0f, Screen.width, unit), "Quick pops in a row build a combo", small, new Color(1, 1, 1, 0.75f));
            float iy = Screen.height * 0.26f + unit * 3.85f, isz = unit * 0.8f;
            GUI.DrawTexture(new Rect(Screen.width / 2f - unit * 4.6f, iy + (unit - isz) / 2, isz, isz), bombTex);
            Text(new Rect(Screen.width / 2f - unit * 3.6f, iy, unit * 8.2f, unit), "Don't tap the spiky bombs!", Scaled(small, 1), BombRed);
            if (best > 0) Text(new Rect(0, Screen.height * 0.26f + unit * 5.2f, Screen.width, unit), $"High score  {best}", mid, Gold);
            Text(new Rect(0, Screen.height * 0.72f, Screen.width, unit), "Tap to start", mid, new Color(1, 1, 1, 0.55f + 0.45f * Mathf.Sin(Time.time * 4)));
            return;
        }

        if (state == State.Playing)
        {
            Text(new Rect(0, top, Screen.width, unit * 1.8f), score.ToString(), Scaled(big, 1 + scorePunch * 0.25f), Color.white);
            Text(new Rect(0, top + unit * 1.7f, Screen.width, unit * 0.8f), $"Best {Mathf.Max(best, score)}", small, newBest ? Gold : new Color(1, 1, 1, 0.55f));
            DrawLives(unit, top + unit * 2.7f);
            int mult = Mathf.Min(3, 1 + (combo - 1) / 8);
            if (combo >= 2 && Time.time - lastPop < ComboWindow)
                Text(new Rect(0, top + unit * 3.6f, Screen.width, unit), mult > 1 ? $"Combo {combo}  x{mult}" : $"Combo {combo}", small, Gold);
            return;
        }

        // Game over: a panel with the score, the high score and a Restart button.
        float k = EaseOutBack(Mathf.Clamp01((Time.time - overAt) / 0.4f));
        GUI.color = new Color(0, 0, 0, 0.45f * Mathf.Clamp01((Time.time - overAt) * 3));
        GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
        GUI.color = Color.white;

        float w = Mathf.Min(Screen.width - unit, unit * 10), h = unit * 9.5f;
        var panel = new Rect((Screen.width - w) / 2, (Screen.height - h) / 2 + (1 - k) * unit * 3, w, h);
        GUI.DrawTexture(panel, panelTex);
        Text(new Rect(panel.x, panel.y + unit * 0.6f, w, unit), gameOverText, mid, new Color(1, 1, 1, 0.7f));
        Text(new Rect(panel.x, panel.y + unit * 1.6f, w, unit * 2.2f), score.ToString(), Scaled(big, 1.5f), Color.white);
        if (newBest)
            Text(new Rect(panel.x, panel.y + unit * 3.9f, w, unit), "New high score!", mid, Color.Lerp(Gold, Color.white, 0.3f + 0.3f * Mathf.Sin(Time.time * 6)));
        else
            Text(new Rect(panel.x, panel.y + unit * 3.9f, w, unit), $"High score  {best}", mid, Gold);

        var btn = new Rect(panel.x + w * 0.15f, panel.y + unit * 5.9f, w * 0.7f, unit * 2f);
        if (Time.time - overAt > 0.6f)   // a short pause, so a tap meant for an orb can't hit it
        {
            GUI.backgroundColor = new Color(0.45f, 0.85f, 0.55f);
            if (GUI.Button(btn, "Restart", button)) { Play(sPop, 1.2f, 0.5f); StartGame(); }
            GUI.backgroundColor = Color.white;
        }
    }

    void DrawLives(float unit, float y)
    {
        float s = unit * 0.55f, gap = s * 0.4f, x = (Screen.width - (MaxLives * s + (MaxLives - 1) * gap)) / 2;
        for (int i = 0; i < MaxLives; i++)
        {
            var r = new Rect(x + i * (s + gap), y, s, s);
            if (i < lives) { GUI.color = Color.white; GUI.DrawTexture(r, lifeTex); }
            else
            {
                float k = Mathf.Clamp01((Time.time - lifeLostAt) / 0.4f);
                if (i == lives && k < 1)
                {
                    float g = s * (1 + k);
                    GUI.color = new Color(1, 0.3f, 0.35f, 1 - k);
                    GUI.DrawTexture(new Rect(r.center.x - g / 2, r.center.y - g / 2, g, g), lifeTex);
                }
                GUI.color = new Color(1, 1, 1, 0.18f);
                GUI.DrawTexture(r, dotTex);
            }
        }
        GUI.color = Color.white;
    }

    void Styles(float unit)
    {
        if (big == null)
        {
            big = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            mid = new GUIStyle(big);
            small = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter };
            button = new GUIStyle(GUI.skin.button) { fontStyle = FontStyle.Bold, border = new RectOffset(20, 20, 20, 20) };
            button.normal.background = button.hover.background = button.active.background = buttonTex;
            button.normal.textColor = button.hover.textColor = new Color(0.05f, 0.12f, 0.07f);
            button.active.textColor = Color.white;
        }
        big.fontSize = Mathf.RoundToInt(unit * 1.2f);
        mid.fontSize = Mathf.RoundToInt(unit * 0.7f);
        small.fontSize = Mathf.RoundToInt(unit * 0.5f);
        button.fontSize = Mathf.RoundToInt(unit * 0.8f);
    }

    readonly Dictionary<GUIStyle, GUIStyle> scaled = new Dictionary<GUIStyle, GUIStyle>();
    GUIStyle Scaled(GUIStyle st, float by)
    {
        if (!scaled.TryGetValue(st, out var s)) scaled[st] = s = new GUIStyle(st);
        s.fontSize = Mathf.RoundToInt(st.fontSize * by);
        return s;
    }

    // Text with a soft drop shadow so it reads over the orbs.
    static void Text(Rect r, string text, GUIStyle st, Color c)
    {
        float o = Mathf.Max(1, st.fontSize / 20f);
        st.normal.textColor = new Color(0, 0, 0, c.a * 0.45f);
        GUI.Label(new Rect(r.x + o, r.y + o, r.width, r.height), text, st);
        st.normal.textColor = c;
        GUI.Label(r, text, st);
    }

    // ---------------------------------------------------------------- helpers

    Vector3 World(float vx, float vy) => WorldAt(vx, vy, 0);
    Vector3 WorldAt(float vx, float vy, float z) => cam.ViewportToWorldPoint(new Vector3(vx, vy, z - camHome.z)) - (cam.transform.position - camHome);

    static float EaseOutBack(float x) { const float c = 1.7f; x -= 1; return 1 + (c + 1) * x * x * x + c * x * x; }

    GameObject Quad(string name, Texture tex, int order)
    {
        var go = new GameObject(name);
        go.AddComponent<MeshFilter>().sharedMesh = quad;
        var r = go.AddComponent<MeshRenderer>();
        r.material = new Material(shader) { mainTexture = tex };
        r.sortingOrder = order;
        return go;
    }

    static Mesh QuadMesh()
    {
        var m = new Mesh
        {
            vertices = new[] { new Vector3(-0.5f, -0.5f), new Vector3(0.5f, -0.5f), new Vector3(-0.5f, 0.5f), new Vector3(0.5f, 0.5f) },
            uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) },
            triangles = new[] { 0, 2, 1, 2, 3, 1 },
        };
        m.RecalculateBounds();
        return m;
    }

    delegate Color Pixel(float dx, float dy, float d);
    static Texture2D Make(int w, int h, Pixel f)
    {
        var t = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var px = new Color[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float dx = (x + 0.5f) / w * 2 - 1, dy = (y + 0.5f) / h * 2 - 1;
                px[y * w + x] = f(dx, dy, Mathf.Sqrt(dx * dx + dy * dy));
            }
        t.SetPixels(px);
        t.Apply();
        return t;
    }

    // A shaded ball in the given colour with a white highlight, a bright rim and a soft halo around it.
    static Texture2D OrbTexture(Color c) => Make(128, 128, (dx, dy, d) =>
    {
        const float R = 0.71f;
        float inner = d / R;
        Color body = c * Mathf.Lerp(1.05f, 0.62f, inner * inner);
        body = Color.Lerp(body, Color.white, Mathf.SmoothStep(0.82f, 1f, inner) * 0.35f);           // rim light
        float spot = Mathf.Clamp01(1 - Vector2.Distance(new Vector2(dx, dy), new Vector2(-0.26f, 0.3f)) / 0.22f);
        body = Color.Lerp(body, Color.white, spot * spot * 0.9f);                                    // highlight
        float bodyA = Mathf.Clamp01((R - d) / 0.025f);
        float haloA = 0.4f * Mathf.Pow(Mathf.Clamp01(1 - (d - R * 0.9f) / (1 - R * 0.9f)), 2);
        Color o = Color.Lerp(c, body, bodyA);
        o.a = Mathf.Max(bodyA, haloA);
        return o;
    });

    // A dark spiky ball with a glowing red rim, so it reads as "don't touch" next to the bright orbs.
    static Texture2D BombTexture() => Make(128, 128, (dx, dy, d) =>
    {
        float a = Mathf.Atan2(dy, dx);
        float r = 0.58f + 0.17f * Mathf.Pow(Mathf.Max(0, Mathf.Cos(a * 8)), 6);   // eight spikes
        float inside = Mathf.Clamp01((r - d) / 0.025f);
        float rim = Mathf.SmoothStep(r - 0.16f, r, d);
        Color body = Color.Lerp(new Color(0.16f, 0.08f, 0.12f), BombRed, rim * 0.9f);
        float spot = Mathf.Clamp01(1 - Vector2.Distance(new Vector2(dx, dy), new Vector2(-0.2f, 0.22f)) / 0.15f);
        body = Color.Lerp(body, new Color(1, 0.8f, 0.75f), spot * spot * 0.6f);
        float glow = 0.55f * Mathf.Pow(Mathf.Clamp01(1 - (d - r) / (1 - r)), 2);
        Color o = Color.Lerp(BombRed, body, inside);
        o.a = Mathf.Max(inside, glow);
        return o;
    });

    static Texture2D DotTexture() => Make(32, 32, (dx, dy, d) => new Color(1, 1, 1, Mathf.Pow(Mathf.Clamp01(1 - d), 1.6f)));

    static Texture2D RingTexture() => Make(128, 128, (dx, dy, d) => new Color(1, 1, 1, Mathf.Clamp01(1 - Mathf.Abs(d - 0.85f) / 0.08f)));

    static Texture2D BackgroundTexture() => Make(64, 128, (dx, dy, d) =>
    {
        Color low = new Color(0.02f, 0.02f, 0.07f), high = new Color(0.13f, 0.06f, 0.24f);
        Color c = Color.Lerp(low, high, (dy + 1) / 2);
        c *= 1 - 0.35f * Mathf.Clamp01(Mathf.Abs(dx) - 0.4f);  // darker at the sides
        c.a = 1;
        return c;
    });

    static Texture2D VignetteTexture() => Make(64, 64, (dx, dy, d) => new Color(1, 1, 1, Mathf.SmoothStep(0.55f, 1.35f, d)));

    // A rounded rectangle; used 9-sliced for the button and the game-over panel.
    static Texture2D RoundedTexture(Color c) => Make(64, 64, (dx, dy, d) =>
    {
        float px = Mathf.Abs(dx) * 32, py = Mathf.Abs(dy) * 32;  // 0..32 from the centre
        float qx = Mathf.Max(px - 18, 0), qy = Mathf.Max(py - 18, 0);
        float edge = Mathf.Sqrt(qx * qx + qy * qy) - 14;          // radius 14 corners
        var o = c;
        o.a *= Mathf.Clamp01(0.5f - edge);
        return o;
    });

    // ---------------------------------------------------------------- sound (made in code)

    const int Rate = 44100;
    delegate float Wave(float t);

    static AudioClip Synth(string name, float seconds, Wave f)
    {
        int n = (int)(seconds * Rate);
        var data = new float[n];
        for (int i = 0; i < n; i++) data[i] = Mathf.Clamp(f(i / (float)Rate), -1, 1);
        var clip = AudioClip.Create(name, n, 1, Rate, false);
        clip.SetData(data, 0);
        return clip;
    }

    static float Sweep(float t, float from, float to, float k) => 2 * Mathf.PI * ((from - to) * (1 - Mathf.Exp(-k * t)) / k + to * t);

    void MakeSounds()
    {
        var rng = new System.Random(7);
        float Noise() => (float)rng.NextDouble() * 2 - 1;

        // A bubbly pop: a quick downward chirp with a click of noise at the start.
        sPop = Synth("pop", 0.22f, t =>
            Mathf.Sin(Sweep(t, 950, 320, 20)) * Mathf.Exp(-t * 22) * (1 - Mathf.Exp(-t * 900)) * 0.8f + Noise() * Mathf.Exp(-t * 120) * 0.25f);

        // A soft low "bloop" falling in pitch.
        sMiss = Synth("miss", 0.35f, t =>
        {
            float s = Mathf.Sin(Sweep(t, 330, 130, 6));
            return (float)System.Math.Tanh(s * 2) * 0.5f * Mathf.Exp(-t * 7) * (1 - Mathf.Exp(-t * 400));
        });

        // Three falling notes.
        sOver = Synth("over", 0.9f, t =>
        {
            float[] notes = { 523.25f, 392f, 261.63f };
            int i = Mathf.Min(2, (int)(t / 0.2f));
            float lt = t - i * 0.2f;
            return Mathf.Sin(2 * Mathf.PI * notes[i] * t) * Mathf.Exp(-lt * (i == 2 ? 4 : 9)) * (1 - Mathf.Exp(-lt * 300)) * 0.5f;
        });

        // A low boom for tapping a bomb.
        float lp = 0;
        sBomb = Synth("bomb", 0.8f, t =>
        {
            lp += (Noise() - lp) * 0.06f;
            return (lp * 2.2f + Mathf.Sin(Sweep(t, 120, 45, 8)) * 0.7f) * Mathf.Exp(-t * 5) * (1 - Mathf.Exp(-t * 600));
        });

        // A bright two-note chime for beating the high score.
        sBest = Synth("best", 0.7f, t =>
        {
            float f = t < 0.1f ? 1046.5f : 1568f, lt = t < 0.1f ? t : t - 0.1f;
            float w = Mathf.Sin(2 * Mathf.PI * f * t) + 0.3f * Mathf.Sin(4 * Mathf.PI * f * t);
            return w * Mathf.Exp(-lt * 7) * (1 - Mathf.Exp(-lt * 500)) * 0.35f;
        });
    }
}
