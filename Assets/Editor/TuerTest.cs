#if UNITY_EDITOR
using System.Collections;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>Geht auf verschiedene Arten durch alle Tueren und misst, ob man haengen bleibt oder zurueckgedrueckt wird.</summary>
public static partial class AblaufTest
{
    [MenuItem("Tools/Game/Tueren testen (Play Mode)")]
    private static void StartenTueren() => Beginne("Tueren");

    private static IEnumerator TuerLauf()
    {
        yield return 3f; GameFlow.Instance.CreateRoom(true);
        float ende = Time.realtimeSinceStartup + 90f; while (!InLobby && Time.realtimeSinceStartup < ende) yield return 0.2f;
        yield return 1f; LobbyManager.Instance.SelectCharacter(1); yield return 0.4f; LobbyManager.Instance.SetReady(true);
        ende = Time.realtimeSinceStartup + 30f; while (R.CurrentPhase != GameRules.Phase.Keys && Time.realtimeSinceStartup < ende) yield return 0.2f; yield return 2f;
        TeamTasks.Instance.Skip(); for (int i = 0; i < R.Count; i++) if (R.Get(i).id != 0) { Bot b = R.BodyOf(R.Get(i).id).GetComponent<Bot>(); b.puppet = true; b.StopAllCoroutines(); }
        CharacterController cc = Ich.GetComponent<CharacterController>(); Door[] tueren = DoorManager.Instance.doors.Where(d => d != null && !d.locked && d.Chamber < 0).Where((d, i) => i % 3 == 0).ToArray(); Schreibe($"{tueren.Length} Tueren");
        // Gehen sie wieder zu, wenn niemand mehr im Weg ist? Ganz auf und nur angestossen
        foreach (bool ganz in new[] { true, false })
        {
            Door t = tueren[0]; Vector3 quer = t.Middle - t.leaves[0].position; quer.y = 0; Vector3 vor = Vector3.Cross(Vector3.up, quer.normalized); Ich.Teleport(t.Middle - vor * 1.7f, Quaternion.LookRotation(vor)); yield return 0.3f;
            FPSController.testInput = Vector2.up; float seit = Time.time; while (Vector3.Dot(Ich.transform.position - t.Middle, vor) < (ganz ? 0f : -0.55f) && Time.time < seit + 5f) yield return 0f; FPSController.testInput = Vector2.zero; yield return ganz ? 6f : 0.2f;
            float drin = Feld<float>(t, "currentProgress"); if (ganz) FPSController.testInput = Vector2.up; else Ich.Teleport(t.Middle - vor * 2.5f, Quaternion.LookRotation(vor)); yield return 1f; FPSController.testInput = Vector2.zero; yield return 9f;
            Schreibe($"{(ganz ? "Darin gestanden" : "Nur angestossen")}: Tuer {drin:F2} offen, 10 s nachdem man weg ist {Feld<float>(t, "currentProgress"):F2}, fest {Feld<Collider[]>(t, "leafColliders").All(c => !Physics.GetIgnoreCollision(cc, c))}");
        }
        // Arten: 0 rennen, 1 rennen + kurz davor stehen + langsam weiter, 2 in der Tuer stehen bleiben, 3 in der Tuer umdrehen, 4 hinter jemandem her, waehrend sie zufaellt
        string[] arten = { "durchrennen", "rennen, stoppen, langsam weiter", "in der Tuer stehen", "in der Tuer umdrehen", "waehrend sie zufaellt" };
        for (int art = 0; art < arten.Length; art++)
        {
            int fest = 0, gedrueckt = 0, laeufe = 0; string wo = ""; float summe = 0f;
            foreach (Door t in tueren) foreach (float seite in new[] { 1f, -1f }) foreach (float daneben in new[] { -0.28f, 0.28f })
            {
                Vector3 quer = t.Middle - t.leaves[0].position; quer.y = 0; Vector3 vor = Vector3.Cross(Vector3.up, quer.normalized) * seite; float boden = float.NaN;
                Vector3 start = t.Middle - vor * 1.7f; if (!UnityEngine.AI.NavMesh.SamplePosition(start + Vector3.down * 1f, out UnityEngine.AI.NavMeshHit a, 1.2f, UnityEngine.AI.NavMesh.AllAreas) || !UnityEngine.AI.NavMesh.SamplePosition(t.Middle + vor * 1.3f + Vector3.down, out UnityEngine.AI.NavMeshHit z, 1.2f, UnityEngine.AI.NavMesh.AllAreas)) continue;
                boden = a.position.y; if (Vector3.ProjectOnPlane(a.position - start, Vector3.up).magnitude > 0.5f || Vector3.ProjectOnPlane(z.position - t.Middle - vor * 1.3f, Vector3.up).magnitude > 0.3f) continue;
                DoorManager.Instance.SetOpen(t.index, false); t.SetOpen(false, true); Ich.Teleport(new Vector3(a.position.x, boden + 1.05f, a.position.z) + quer.normalized * daneben, Quaternion.LookRotation(vor)); FPSController.testInput = Vector2.zero; yield return 0.15f;
                if (art == 4) { DoorManager.Instance.SetOpen(t.index, true, seite > 0 ? 1 : -1); yield return 0.9f; DoorManager.Instance.SetOpen(t.index, false); yield return 0.5f; }
                laeufe++; float zeit = Time.time, letzte = -9f, zurueck = 0f, tiefe = -9f, halt = -1f; Vector3 vorher = new Vector3(0, -999f, 0); bool umgedreht = false; int frame = -1;
                float Tiefe() => Vector3.Dot(Ich.transform.position - t.Middle, vor);
                while (Time.time < zeit + 12f)
                {
                    if (frame == Time.frameCount) { yield return 0f; continue; } frame = Time.frameCount; tiefe = Tiefe(); bool renn = art < 2; Vector2 will = Vector2.up;
                    if (art == 1 && tiefe > -0.6f && halt < 0f) halt = Time.time; if (art == 2 && tiefe > -0.05f && halt < 0f) halt = Time.time; if (art == 3 && tiefe > 0.2f && halt < 0f) halt = Time.time; if (art == 3 && halt > 0f && Time.time > halt + 1.5f) umgedreht = true;
                    bool steht = halt > 0f && Time.time < halt + (art == 2 ? 6.5f : art == 3 ? 1.5f : 1.6f); if (steht) will = Vector2.zero; if (halt > 0f && !steht) renn = false; if (umgedreht) will = Vector2.down;
                    Vector3 jetzt = Ich.transform.position; if (steht && Time.time > halt + 0.15f && vorher.y > -900f) { Vector3 s = jetzt - vorher; s.y = 0; zurueck += s.magnitude; } vorher = jetzt;
                    float weiter = umgedreht ? letzte - tiefe : tiefe - letzte; if (letzte > -9f && Mathf.Abs(weiter) < 0.5f && weiter < -0.002f && !steht && Time.time > halt + 1.9f) zurueck -= weiter; letzte = tiefe;
                    FPSController.testInput = will; FPSController.testSprint = renn; if (umgedreht ? tiefe < -1.1f : tiefe > 1.1f) break; yield return 0f;
                }
                FPSController.testInput = Vector2.zero; float dauer = Time.time - zeit; summe += dauer; bool durch = umgedreht ? tiefe < -1f : tiefe > 1f;
                if (!durch) { fest++; wo += $" {t.name}{(seite > 0 ? "+" : "-")}({tiefe:F1})"; } if (zurueck > 0.08f) { gedrueckt++; wo += $" {t.name}{(seite > 0 ? "+" : "-")}<{zurueck:F2}m"; }
            }
            Schreibe($"{arten[art]}: {laeufe} Laeufe, haengen {fest}, zurueckgedrueckt {gedrueckt}, im Schnitt {summe / Mathf.Max(1, laeufe):F1} s.{(wo.Length > 700 ? wo.Substring(0, 700) : wo)}");
        }
        FPSController.testInput = null;
    }
}
#endif
