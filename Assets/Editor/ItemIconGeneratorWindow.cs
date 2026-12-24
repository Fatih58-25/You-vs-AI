#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEngine;

public class ItemIconGeneratorWindow : EditorWindow
{
    private ItemData targetItemData;
    private GameObject targetPrefab;

    private string outputFolder = "Assets/Items/Icons";
    private int resolution = 512;
    private Vector3 itemRotation = new Vector3(18f, 35f, 0f);
    private float distanceMultiplier = 1.5f;
    private float lightIntensity = 2.5f;
    private Color lightColor = new Color(1f, 0.98f, 0.94f, 1f);
    private bool autoAssignToItemData = true;

    private Texture2D livePreview;
    private Vector3 stageOrigin = new Vector3(0f, -600f, 0f);

    [MenuItem("Tools/Game/Item Icon Generator")]
    public static void ShowWindow()
    {
        var window = GetWindow<ItemIconGeneratorWindow>("Item Icon Generator");
        window.minSize = new Vector2(360f, 540f);
    }

    private void OnDisable()
    {
        if (livePreview != null)
        {
            DestroyImmediate(livePreview);
            livePreview = null;
        }
    }

    private void OnGUI()
    {
        GUILayout.Label("Item Icon Generator (Transparent PNG)", EditorStyles.boldLabel);
        EditorGUILayout.Space(6);

        EditorGUI.BeginChangeCheck();

        targetItemData = (ItemData)EditorGUILayout.ObjectField("Item Data (Optional)", targetItemData, typeof(ItemData), false);

        if (targetItemData != null && targetItemData.worldPrefab != null)
        {
            targetPrefab = targetItemData.worldPrefab;
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.ObjectField("Prefab (From ItemData)", targetPrefab, typeof(GameObject), false);
            }
            autoAssignToItemData = EditorGUILayout.Toggle("Auto-Assign to ItemData", autoAssignToItemData);
        }
        else
        {
            targetPrefab = (GameObject)EditorGUILayout.ObjectField("Target Prefab", targetPrefab, typeof(GameObject), false);
        }

        EditorGUILayout.Space(8);
        outputFolder = EditorGUILayout.TextField("Output Folder", outputFolder);
        resolution = EditorGUILayout.IntPopup("Resolution", resolution, new[] { "256", "512", "1024" }, new[] { 256, 512, 1024 });

        EditorGUILayout.Space(6);
        itemRotation = EditorGUILayout.Vector3Field("Rotation", itemRotation);
        distanceMultiplier = EditorGUILayout.Slider("Zoom / Padding", distanceMultiplier, 0.9f, 3.0f);
        lightIntensity = EditorGUILayout.Slider("Light Intensity", lightIntensity, 0.2f, 8.0f);
        lightColor = EditorGUILayout.ColorField("Light Color", lightColor);

        bool changed = EditorGUI.EndChangeCheck();

        EditorGUILayout.Space(10);

        // Live preview area
        Rect previewRect = GUILayoutUtility.GetRect(220f, 220f, GUILayout.ExpandWidth(true));
        EditorGUI.DrawRect(previewRect, new Color(0.14f, 0.14f, 0.15f, 1f));

        if (targetPrefab != null && (changed || livePreview == null))
        {
            RefreshPreview();
        }

        if (livePreview != null)
        {
            float size = Mathf.Min(previewRect.width, previewRect.height) - 12f;
            Rect centered = new Rect(
                previewRect.x + (previewRect.width - size) * 0.5f,
                previewRect.y + (previewRect.height - size) * 0.5f,
                size,
                size
            );
            GUI.DrawTexture(centered, livePreview, ScaleMode.ScaleToFit, true);
        }
        else
        {
            GUIStyle centeredLabel = new GUIStyle(EditorStyles.centeredGreyMiniLabel) { alignment = TextAnchor.MiddleCenter };
            GUI.Label(previewRect, "Assign an ItemData or Prefab to preview", centeredLabel);
        }

        EditorGUILayout.Space(10);

        using (new EditorGUI.DisabledScope(targetPrefab == null))
        {
            if (GUILayout.Button("Refresh Preview", GUILayout.Height(28)))
            {
                RefreshPreview();
            }

            EditorGUILayout.Space(4);

            if (GUILayout.Button("Generate & Save PNG Icon", GUILayout.Height(36)))
            {
                GenerateAndSaveIcon();
            }
        }
    }

    private void RefreshPreview()
    {
        if (livePreview != null)
        {
            DestroyImmediate(livePreview);
            livePreview = null;
        }

        if (targetPrefab == null) return;
        livePreview = RenderPrefabToTexture(targetPrefab, 256);
        Repaint();
    }

    private void GenerateAndSaveIcon()
    {
        if (targetPrefab == null) return;

        if (!Directory.Exists(outputFolder))
        {
            Directory.CreateDirectory(outputFolder);
        }

        Texture2D tex = RenderPrefabToTexture(targetPrefab, resolution);
        if (tex == null) return;

        string fileBaseName = targetItemData != null ? targetItemData.name : targetPrefab.name;
        string assetPath = Path.Combine(outputFolder, $"{fileBaseName}_Icon.png").Replace("\\", "/");

        byte[] pngBytes = tex.EncodeToPNG();
        File.WriteAllBytes(assetPath, pngBytes);
        DestroyImmediate(tex);

        AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);

        TextureImporter importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
        if (importer != null)
        {
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.alphaIsTransparency = true;
            importer.mipmapEnabled = false;
            importer.SaveAndReimport();
        }

        if (autoAssignToItemData && targetItemData != null)
        {
            Sprite savedSprite = AssetDatabase.LoadAssetAtPath<Sprite>(assetPath);
            if (savedSprite != null)
            {
                targetItemData.icon = savedSprite;
                EditorUtility.SetDirty(targetItemData);
                AssetDatabase.SaveAssets();
            }
        }

        Debug.Log($"[ItemIconGenerator] Saved transparent icon to: {assetPath}");
        EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<Object>(assetPath));
    }

    private Texture2D RenderPrefabToTexture(GameObject prefab, int res)
    {
        GameObject stageRoot = new GameObject("_IconGenStage");
        stageRoot.hideFlags = HideFlags.HideAndDontSave;
        stageRoot.transform.position = stageOrigin;

        RenderTexture rt = new RenderTexture(res, res, 24, RenderTextureFormat.ARGB32);
        RenderTexture previousRT = RenderTexture.active;

        try
        {
            GameObject instance = Instantiate(prefab, stageRoot.transform);
            instance.hideFlags = HideFlags.HideAndDontSave;
            instance.transform.localPosition = Vector3.zero;
            instance.transform.localRotation = Quaternion.Euler(itemRotation);

            // Compute combined bounds so any mesh size fits nicely
            Renderer[] renderers = instance.GetComponentsInChildren<Renderer>(true);
            Bounds bounds = new Bounds(instance.transform.position, Vector3.one * 0.25f);
            if (renderers.Length > 0)
            {
                bounds = renderers[0].bounds;
                for (int i = 1; i < renderers.Length; i++)
                    bounds.Encapsulate(renderers[i].bounds);
            }

            instance.transform.position += (stageRoot.transform.position - bounds.center);

            // Dedicated camera with transparent clear background
            GameObject camObj = new GameObject("_IconGenCam");
            camObj.hideFlags = HideFlags.HideAndDontSave;
            camObj.transform.SetParent(stageRoot.transform, false);
            Camera cam = camObj.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
            cam.fieldOfView = 30f;
            cam.nearClipPlane = 0.01f;
            cam.farClipPlane = 100f;
            cam.targetTexture = rt;

            float maxExtent = Mathf.Max(bounds.extents.x, bounds.extents.y, bounds.extents.z, 0.05f);
            float distance = maxExtent / Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * distanceMultiplier;
            camObj.transform.localPosition = new Vector3(0f, 0f, -distance);
            camObj.transform.LookAt(stageRoot.transform.position);

            // Local point light so the main scene is never affected
            GameObject keyLightObj = new GameObject("_IconGenLight");
            keyLightObj.hideFlags = HideFlags.HideAndDontSave;
            keyLightObj.transform.SetParent(stageRoot.transform, false);
            keyLightObj.transform.localPosition = new Vector3(-distance * 0.6f, distance * 0.7f, -distance * 0.9f);
            Light keyLight = keyLightObj.AddComponent<Light>();
            keyLight.type = LightType.Point;
            keyLight.range = distance * 6f;
            keyLight.intensity = lightIntensity * distance * distance;
            keyLight.color = lightColor;

            // Render & read pixels with alpha preserved
            cam.Render();
            RenderTexture.active = rt;

            Texture2D output = new Texture2D(res, res, TextureFormat.RGBA32, false);
            output.ReadPixels(new Rect(0, 0, res, res), 0, 0);
            output.Apply();

            cam.targetTexture = null;
            return output;
        }
        finally
        {
            RenderTexture.active = previousRT;
            rt.Release();
            DestroyImmediate(rt);
            DestroyImmediate(stageRoot);
        }
    }
}
#endif
