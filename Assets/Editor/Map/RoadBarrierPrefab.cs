using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Buduje prefab barierki drogowej (Assets/Prefabs/Mission/RoadBarrier.prefab) z materiałami i teksturą pasów.
/// Powstaje sam, gdy go brakuje; ręczna przebudowa: Tools/Mission/Rebuild Road Barrier.
/// Barierka ma 2 m szerokości i ok. 0,9 m wysokości: da się ją przeskoczyć, a wjechanie w nią przewraca.
/// </summary>
[InitializeOnLoad]
public static class RoadBarrierPrefab
{
    const string PrefabPath = "Assets/Prefabs/Mission/RoadBarrier.prefab";
    const string Dir = "Assets/Materials/Mission";
    const string TexturePath = Dir + "/RoadBarrierStripes.png";

    static RoadBarrierPrefab()
    {
        EditorApplication.delayCall += () =>
        {
            if (!EditorApplication.isPlayingOrWillChangePlaymode && !File.Exists(PrefabPath)) Build();
        };
    }

    [MenuItem("Tools/Mission/Rebuild Road Barrier")]
    static void Build()
    {
        var stripes = Material("RoadBarrierStripes", Color.white, 0.35f);
        stripes.SetTexture("_BaseMap", StripeTexture());
        var metal = Material("RoadBarrierMetal", new Color(0.16f, 0.16f, 0.17f), 0.4f);
        var lamp = Material("RoadBarrierLamp", new Color(1f, 0.55f, 0.05f), 0.7f);
        lamp.EnableKeyword("_EMISSION");
        lamp.SetColor("_EmissionColor", new Color(1f, 0.45f, 0f) * 1.5f);
        lamp.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;

        var root = new GameObject("RoadBarrier");   // punkt odniesienia: środek podstawy, deski wzdłuż osi X
        var t = root.transform;

        Part(t, "BoardTop", PrimitiveType.Cube, new Vector3(0f, 0.76f, 0f), new Vector3(2f, 0.22f, 0.05f), stripes);
        Part(t, "BoardBottom", PrimitiveType.Cube, new Vector3(0f, 0.42f, 0f), new Vector3(2f, 0.18f, 0.05f), stripes);

        for (int side = -1; side <= 1; side += 2)
        {
            float x = side * 0.82f;
            Part(t, "Post", PrimitiveType.Cube, new Vector3(x, 0.46f, 0.055f), new Vector3(0.07f, 0.86f, 0.06f), metal);
            Part(t, "Foot", PrimitiveType.Cube, new Vector3(x, 0.035f, 0f), new Vector3(0.18f, 0.07f, 0.55f), metal);
            Part(t, "LampBase", PrimitiveType.Cube, new Vector3(x, 0.905f, 0.03f), new Vector3(0.12f, 0.05f, 0.1f), metal);
            Part(t, "Lamp", PrimitiveType.Sphere, new Vector3(x, 0.98f, 0.03f), new Vector3(0.13f, 0.13f, 0.09f), lamp);
        }

        // Jeden prosty zderzacz na całość: rower nie zahacza o nóżki ani lampy.
        var box = root.AddComponent<BoxCollider>();
        box.center = new Vector3(0f, 0.44f, 0f);
        box.size = new Vector3(2f, 0.88f, 0.12f);

        Directory.CreateDirectory(Path.GetDirectoryName(PrefabPath));
        PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        Object.DestroyImmediate(root);
        AssetDatabase.SaveAssets();
        Debug.Log("[RoadBarrier] Zbudowano " + PrefabPath);
    }

    static void Part(Transform parent, string name, PrimitiveType type, Vector3 position, Vector3 size, Material material)
    {
        var go = GameObject.CreatePrimitive(type);
        go.name = name;
        Object.DestroyImmediate(go.GetComponent<Collider>());
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localScale = size;
        go.GetComponent<MeshRenderer>().sharedMaterial = material;
    }

    static Material Material(string name, Color color, float smoothness)
    {
        Directory.CreateDirectory(Dir);
        string path = $"{Dir}/{name}.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            AssetDatabase.CreateAsset(material, path);
        }
        material.SetColor("_BaseColor", color);
        material.SetFloat("_Smoothness", smoothness);
        EditorUtility.SetDirty(material);
        return material;
    }

    /// <summary>Czerwono-białe skosy w proporcji deski (ok. 10:1), żeby pasy nie były rozciągnięte.</summary>
    static Texture2D StripeTexture()
    {
        const int width = 640, height = 64, stripe = 64;
        var texture = new Texture2D(width, height, TextureFormat.RGB24, false);
        var red = new Color(0.82f, 0.08f, 0.05f);
        var white = new Color(0.93f, 0.93f, 0.9f);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                texture.SetPixel(x, y, (x + y) / stripe % 2 == 0 ? red : white);
        Directory.CreateDirectory(Dir);
        File.WriteAllBytes(TexturePath, texture.EncodeToPNG());
        Object.DestroyImmediate(texture);
        AssetDatabase.ImportAsset(TexturePath);
        return AssetDatabase.LoadAssetAtPath<Texture2D>(TexturePath);
    }
}
