#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

/// <summary>Hebel und Tresor fuer die gemeinsamen Aufgaben: sucht in den Raeumen freie Stellen an der Wand und baut sie dort auf.</summary>
public static partial class CharaktereEinbauen
{
    private static readonly string[] HebelRaeume = { "Heizraum", "Weinkeller", "Lager", "Bibliothek", "Speisesaal", "Wintergarten", "Atelier", "Kapelle", "Kinderzimmer" };

    [MenuItem("Tools/Game/Aufgaben einbauen")]
    private static void NurAufgaben()
    {
        log = new StringBuilder();
        EditorSceneManager.SaveOpenScenes();
        Scene s = EditorSceneManager.OpenScene("Assets/Scenes/Level1.unity");
        AufgabenEinbauen(s, s.GetRootGameObjects().Select(g => g.GetComponent<LobbyManager>()).First(l => l != null));
        EditorSceneManager.MarkSceneDirty(s); EditorSceneManager.SaveScene(s);
        Schreibe("FERTIG");
    }

    private static void AufgabenEinbauen(Scene s, LobbyManager lobby)
    {
        foreach (GameObject alt in s.GetRootGameObjects()) if (alt.name == "Tasks") Object.DestroyImmediate(alt);
        var wurzel = new GameObject("Tasks"); SceneManager.MoveGameObjectToScene(wurzel, s);
        Physics.SyncTransforms();
        ItemSpawner orte = Object.FindFirstObjectByType<ItemSpawner>();
        NavMesh.RemoveAllNavMeshData(); NavMeshDataInstance netz = NavMesh.AddNavMeshData(Lade<NavMeshData>(NetzPfad));
        Bounds[] dinge = Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None).Where(r => r.enabled && r.gameObject.activeInHierarchy).Select(r => r.bounds).Where(b => b.size.magnitude < 6f).ToArray();
        Door[] tueren = Object.FindObjectsByType<Door>(FindObjectsSortMode.None);

        Material metall = Aufgabenstoff("TaskMetal", new Color(0.13f, 0.14f, 0.15f), 0.7f, 0.35f), rot = Aufgabenstoff("TaskRed", new Color(0.45f, 0.05f, 0.04f), 0.2f, 0.5f), hell = Aufgabenstoff("TaskSteel", new Color(0.5f, 0.5f, 0.48f), 0.85f, 0.55f), lampe = Aufgabenstoff("TaskLamp", new Color(0.12f, 0.09f, 0.05f), 0f, 0.7f);
        lampe.EnableKeyword("_EMISSION"); lampe.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;

        GameObject Teil(Transform an, PrimitiveType art, Vector3 ort, Vector3 mass, Material m, Quaternion dreh = default)
        {
            GameObject g = GameObject.CreatePrimitive(art); Object.DestroyImmediate(g.GetComponent<Collider>());
            g.transform.SetParent(an, false); g.transform.localPosition = ort; g.transform.localScale = mass; g.transform.localRotation = dreh == default ? Quaternion.identity : dreh; g.GetComponent<Renderer>().sharedMaterial = m;
            return g;
        }
        var hebel = new List<TeamTasks.Station>();
        foreach (string name in HebelRaeume)
        {
            int raum = System.Array.IndexOf(orte.roomNames, name);
            if (raum < 0 || !Wandplatz(orte, raum, dinge, tueren, out Vector3 ort, out Vector3 raus)) { Schreibe("Kein Platz fuer einen Hebel: " + name); continue; }
            Transform t = new GameObject("Lever_" + name).transform; t.SetParent(wurzel.transform); t.SetPositionAndRotation(ort, Quaternion.LookRotation(raus));
            Teil(t, PrimitiveType.Cube, new Vector3(0, 0, 0.04f), new Vector3(0.3f, 0.46f, 0.08f), metall);
            Teil(t, PrimitiveType.Cube, new Vector3(0, -0.03f, 0.085f), new Vector3(0.07f, 0.3f, 0.02f), rot);
            GameObject licht = Teil(t, PrimitiveType.Sphere, new Vector3(0, 0.175f, 0.085f), Vector3.one * 0.06f, lampe);
            Transform griff = new GameObject("Handle").transform; griff.SetParent(t, false); griff.localPosition = new Vector3(0, -0.03f, 0.08f); griff.localRotation = Quaternion.Euler(30f, 0, 0);
            Teil(griff, PrimitiveType.Cylinder, new Vector3(0, 0.1f, 0), new Vector3(0.025f, 0.1f, 0.025f), hell);
            Teil(griff, PrimitiveType.Sphere, new Vector3(0, 0.21f, 0), Vector3.one * 0.055f, rot);
            hebel.Add(new TeamTasks.Station { place = t, lamp = licht.GetComponent<Renderer>(), handle = griff, room = raum });
            Schreibe($"Hebel {name}: {ort:F1}");
        }
        TeamTasks.Station tresor = null; Light innen = null;
        {
            int raum = System.Array.IndexOf(orte.roomNames, "Arbeitszimmer");
            if (Wandplatz(orte, raum, dinge, tueren, out Vector3 ort, out Vector3 raus, 0.36f))
            {
                Transform t = new GameObject("Safe").transform; t.SetParent(wurzel.transform); t.SetPositionAndRotation(ort, Quaternion.LookRotation(raus));
                // Ein offener Kasten mit Boden in der Mitte: oben die Schluessel, unten der Rest
                void Platte(float x, float y, float z, float b, float h, float d, Material m) => Teil(t, PrimitiveType.Cube, new Vector3(x, y, z), new Vector3(b, h, d), m);
                Platte(0, 0, 0.01f, 0.76f, 0.62f, 0.02f, metall); Platte(0, 0.295f, 0.165f, 0.76f, 0.03f, 0.33f, metall); Platte(0, -0.295f, 0.165f, 0.76f, 0.03f, 0.33f, metall);
                Platte(-0.365f, 0, 0.165f, 0.03f, 0.62f, 0.33f, metall); Platte(0.365f, 0, 0.165f, 0.03f, 0.62f, 0.33f, metall); Platte(0, 0.005f, 0.16f, 0.7f, 0.02f, 0.3f, hell);
                Transform tuer = new GameObject("Door").transform; tuer.SetParent(t, false); tuer.localPosition = new Vector3(-0.38f, 0, 0.335f);
                Teil(tuer, PrimitiveType.Cube, new Vector3(0.38f, 0, 0.015f), new Vector3(0.76f, 0.62f, 0.03f), metall);
                Teil(tuer, PrimitiveType.Cube, new Vector3(0.38f, 0, 0.033f), new Vector3(0.64f, 0.5f, 0.012f), hell);
                Teil(tuer, PrimitiveType.Cylinder, new Vector3(0.26f, -0.04f, 0.06f), new Vector3(0.16f, 0.02f, 0.16f), metall, Quaternion.Euler(90, 0, 0));
                for (int i = 0; i < 3; i++) Teil(tuer, PrimitiveType.Cylinder, new Vector3(0.26f, -0.04f, 0.085f), new Vector3(0.018f, 0.12f, 0.018f), hell, Quaternion.Euler(0, 0, i * 60));
                for (int i = 0; i < 9; i++) Teil(tuer, PrimitiveType.Cube, new Vector3(0.47f + i % 3 * 0.05f, 0.06f - i / 3 * 0.05f, 0.045f), new Vector3(0.037f, 0.037f, 0.015f), metall);
                GameObject licht = Teil(tuer, PrimitiveType.Sphere, new Vector3(0.52f, 0.15f, 0.045f), Vector3.one * 0.045f, lampe);
                innen = new GameObject("Light").AddComponent<Light>(); innen.transform.SetParent(t, false); innen.transform.localPosition = new Vector3(0, 0.1f, 0.5f);
                innen.type = LightType.Point; innen.range = 1.8f; innen.intensity = 2f; innen.color = new Color(1f, 0.85f, 0.6f); innen.shadows = LightShadows.None; innen.enabled = false;
                tresor = new TeamTasks.Station { place = t, lamp = licht.GetComponent<Renderer>(), handle = tuer, room = raum };
                Schreibe($"Tresor: {ort:F1}");
            }
            else Schreibe("FEHLER: kein Platz fuer den Tresor");
        }
        netz.Remove();

        TeamTasks aufgaben = lobby.GetComponent<TeamTasks>();
        if (aufgaben == null) aufgaben = lobby.gameObject.AddComponent<TeamTasks>();
        var so = new SerializedObject(aufgaben);
        void Eintragen(SerializedProperty p, TeamTasks.Station w)
        {
            p.FindPropertyRelative("place").objectReferenceValue = w.place; p.FindPropertyRelative("lamp").objectReferenceValue = w.lamp; p.FindPropertyRelative("handle").objectReferenceValue = w.handle; p.FindPropertyRelative("room").intValue = w.room;
        }
        SerializedProperty l = so.FindProperty("levers"); l.arraySize = hebel.Count; for (int i = 0; i < hebel.Count; i++) Eintragen(l.GetArrayElementAtIndex(i), hebel[i]);
        if (tresor != null) Eintragen(so.FindProperty("safe"), tresor);
        so.FindProperty("safeLight").objectReferenceValue = innen;
        so.FindProperty("leverSound").objectReferenceValue = RegelTon("Unlock"); so.FindProperty("doneSound").objectReferenceValue = RegelTon("ElevatorDoor"); so.FindProperty("wrongSound").objectReferenceValue = RegelTon("Stamp");
        so.FindProperty("font").objectReferenceValue = Lade<Font>("Assets/UI/BarlowCondensed-SemiBold.ttf");
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(aufgaben);
        // Als Fenster kann man das Spiel groesser und kleiner ziehen
        PlayerSettings.resizableWindow = true; AssetDatabase.SaveAssets();
        Schreibe($"Aufgaben: {hebel.Count} Hebel");
    }

    private static Material Aufgabenstoff(string name, Color farbe, float metall, float glatt)
    {
        string pfad = Stoffe + name + ".mat"; Material m = Lade<Material>(pfad);
        if (m == null) { m = new Material(Shader.Find("Standard")); AssetDatabase.CreateAsset(m, pfad); }
        m.color = farbe; m.SetFloat("_Metallic", metall); m.SetFloat("_Glossiness", glatt); EditorUtility.SetDirty(m);
        return m;
    }

    /// <summary>Eine ebene, leere Stelle an der Wand, vor der man stehen kann. Am besten weit weg von den Tueren.</summary>
    private static bool Wandplatz(ItemSpawner orte, int raum, Bounds[] dinge, Door[] tueren, out Vector3 ort, out Vector3 raus, float tief = 0.1f)
    {
        ort = raus = Vector3.zero; float beste = -1f;
        for (int i = 0; i < orte.points.Length; i++)
        {
            if (orte.pointRooms[i] != raum || orte.pointOnFurniture[i]) continue;
            for (int w = 0; w < 4; w++)
            {
                Vector3 hin = Quaternion.Euler(0, w * 90, 0) * Vector3.forward, auge = orte.points[i] + Vector3.up * 1.4f, quer = Vector3.Cross(Vector3.up, hin);
                if (!Physics.Raycast(auge, hin, out RaycastHit h, 6f, ~0, QueryTriggerInteraction.Ignore) || Vector3.Dot(h.normal, -hin) < 0.99f) continue;
                bool frei = true;
                foreach (Vector3 v in new[] { quer * 0.4f, -quer * 0.4f, Vector3.up * 0.4f, Vector3.down * 0.5f, Vector3.up * 0.9f, Vector3.down * 1.1f })
                    frei &= Physics.Raycast(auge + v, hin, out RaycastHit n, 6.5f, ~0, QueryTriggerInteraction.Ignore) && Mathf.Abs(n.distance - h.distance) < (v.y < -0.8f ? 0.12f : 0.02f);
                if (!frei) continue;
                Vector3 vorn = h.point - hin * 0.75f; vorn.y = orte.points[i].y;
                if (!NavMesh.SamplePosition(vorn, out NavMeshHit boden, 0.3f, NavMesh.AllAreas) || Mathf.Abs(boden.position.y - vorn.y) > 0.3f || orte.RoomAt(boden.position) != raum) continue;
                var kasten = new Bounds(h.point - hin * (0.02f + tief * 0.5f), new Vector3(Mathf.Abs(quer.x) * 0.74f + Mathf.Abs(hin.x) * tief, 0.7f, Mathf.Abs(quer.z) * 0.74f + Mathf.Abs(hin.z) * tief));
                if (dinge.Any(d => d.Intersects(kasten) && !(d.size.y > 2.5f && Mathf.Max(d.size.x, d.size.z) > 2.5f))) continue;
                float tuer = tueren.Min(t => Vector3.Distance(t.transform.position, h.point)); if (tuer < 1.3f) continue;
                float wert = Mathf.Min(tuer, 4f);
                if (wert > beste) (beste, ort, raus) = (wert, h.point, -hin);
            }
        }
        return beste > 0f;
    }
}
#endif
