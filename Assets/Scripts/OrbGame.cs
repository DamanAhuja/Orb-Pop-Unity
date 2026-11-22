using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// Orb Pop: glowing orbs float up from the bottom. Tap them before they drift away.
// Five misses and it's over. Made for touch screens; a mouse works too.
public class OrbGame : MonoBehaviour
{
    static readonly Color[] Palette =
    {
        new Color(0.65f, 0.74f, 0.36f), new Color(0.42f, 0.66f, 1f), new Color(0.78f, 0.57f, 0.92f),
        new Color(0.95f, 0.76f, 0.31f), new Color(1f, 0.42f, 0.51f),
    };

    readonly List<Transform> orbs = new List<Transform>();
    Texture2D glow;
    Camera cam;
    float spawnIn, speed = 1.4f;
    int score, missed, best;
    bool over;
    GUIStyle big, small;

    void Start()
    {
        cam = Camera.main;
        best = PlayerPrefs.GetInt("best", 0);
        glow = Glow();
    }

    Vector3 World(float vx, float vy) => cam.ViewportToWorldPoint(new Vector3(vx, vy, -cam.transform.position.z));

    void Update()
    {
        foreach (var tap in Taps())
        {
            if (over) { Restart(); return; }
            // Plain distance check, no physics: web builds strip engine parts nothing references,
            // and CreatePrimitive's MeshCollider is one of them, so a raycast would hit nothing.
            Vector3 at = cam.ScreenToWorldPoint(new Vector3(tap.x, tap.y, -cam.transform.position.z));
            Transform hit = null;
            float nearest = float.MaxValue;
            foreach (var o in orbs)
            {
                float d = Vector2.Distance(at, o.position);
                if (d <= o.localScale.x * 0.55f && d < nearest) { nearest = d; hit = o; }
            }
            if (hit != null) Pop(hit);
        }
        if (over) return;

        spawnIn -= Time.deltaTime;
        if (spawnIn <= 0)
        {
            Spawn();
            spawnIn = Mathf.Max(0.35f, 1.1f - score * 0.02f);
            speed = 1.4f + score * 0.04f;
        }

        float top = World(0, 1.1f).y;
        for (int i = orbs.Count - 1; i >= 0; i--)
        {
            var o = orbs[i];
            o.position += Vector3.up * speed * Time.deltaTime;
            o.position += Vector3.right * Mathf.Sin(Time.time * 2 + o.GetInstanceID()) * 0.004f;
            if (o.position.y > top)
            {
                orbs.RemoveAt(i);
                Destroy(o.gameObject);
                if (++missed >= 5) GameOver();
            }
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

    void Spawn()
    {
        // A flat quad with a glowing-orb texture. Sprites/Default is a shader Unity always ships;
        // the Standard shader would be left out of the build, since no scene material uses it.
        var orb = GameObject.CreatePrimitive(PrimitiveType.Quad).transform;
        if (orb.TryGetComponent<Collider>(out var collider)) Destroy(collider); // not used (and may be missing in a web build)
        float size = Random.Range(1.0f, 1.6f);
        orb.localScale = Vector3.one * size;
        orb.position = World(Random.Range(0.12f, 0.88f), -0.08f);
        var r = orb.GetComponent<Renderer>();
        r.material = new Material(Shader.Find("Sprites/Default")) { mainTexture = glow, color = Palette[Random.Range(0, Palette.Length)] };
        orbs.Add(orb);
    }

    // White in the middle, fading to the orb's colour, with a soft edge and a small highlight.
    static Texture2D Glow()
    {
        const int n = 128;
        var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        var px = new Color[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = (x + 0.5f) / n * 2 - 1, dy = (y + 0.5f) / n * 2 - 1;
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                float alpha = Mathf.Clamp01((1 - d) / 0.12f);
                float shade = Mathf.Lerp(1f, 0.7f, d * d);
                float spot = Mathf.Clamp01(1 - Vector2.Distance(new Vector2(dx, dy), new Vector2(-0.35f, 0.4f)) / 0.35f);
                float v = Mathf.Min(1, shade + spot * 0.5f);
                px[y * n + x] = new Color(v, v, v, alpha);
            }
        t.SetPixels(px);
        t.Apply();
        return t;
    }

    void Pop(Transform orb)
    {
        orbs.Remove(orb);
        score++;
        StartCoroutine(Burst(orb));
    }

    IEnumerator Burst(Transform orb)
    {
        Vector3 start = orb.localScale;
        for (float t = 0; t < 1; t += Time.deltaTime * 6)
        {
            orb.localScale = start * (1 + t * 0.8f);
            yield return null;
        }
        Destroy(orb.gameObject);
    }

    void GameOver()
    {
        over = true;
        if (score > best) { best = score; PlayerPrefs.SetInt("best", best); PlayerPrefs.Save(); }
        foreach (var o in orbs) Destroy(o.gameObject);
        orbs.Clear();
    }

    void Restart()
    {
        score = missed = 0;
        over = false;
        spawnIn = 0.5f;
    }

    void OnGUI()
    {
        float unit = Screen.height / 20f;
        big ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
        small ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter };
        big.fontSize = Mathf.RoundToInt(unit * 1.2f);
        small.fontSize = Mathf.RoundToInt(unit * 0.55f);
        big.normal.textColor = small.normal.textColor = Color.white;

        if (over)
        {
            GUI.Label(new Rect(0, Screen.height * 0.36f, Screen.width, unit * 1.6f), $"Score {score}", big);
            GUI.Label(new Rect(0, Screen.height * 0.36f + unit * 1.6f, Screen.width, unit), $"Best {best}   ·   Tap to play again", small);
            return;
        }
        GUI.Label(new Rect(0, unit * 0.6f, Screen.width, unit * 1.6f), score.ToString(), big);
        GUI.Label(new Rect(0, unit * 2.1f, Screen.width, unit), score == 0 && missed == 0 ? "Pop the orbs!" : $"Misses {missed}/5", small);
    }
}
