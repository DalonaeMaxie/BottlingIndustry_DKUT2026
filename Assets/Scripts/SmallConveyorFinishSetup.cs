using UnityEngine;

public sealed class SmallConveyorFinishSetup : MonoBehaviour
{
    private static readonly string[] SmallConveyorNames = { "ConveyorSmall", "ConveyorSmall (1)" };
    private Material stainlessMaterial;
    private Material beltMaterial;
    private Material driveMaterial;
    private Texture2D stainlessTexture;
    private Texture2D beltTexture;
    private Texture2D driveTexture;

    private void Start()
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null)
            shader = Shader.Find("Standard");
        if (shader == null)
        {
            Debug.LogError("Small conveyor finishes could not be applied: no supported lit shader was found.", this);
            return;
        }

        stainlessTexture = CreateSurfaceTexture("Brushed Stainless Grain", new Color(0.82f, 0.86f, 0.88f, 1f), 0.035f, 0.08f, true);
        beltTexture = CreateSurfaceTexture("Food Grade Blue PU Belt", new Color(0.08f, 0.22f, 0.28f, 1f), 0.045f, 0.07f, false);
        driveTexture = CreateSurfaceTexture("Powder Coated Drive Finish", new Color(0.24f, 0.28f, 0.31f, 1f), 0.025f, 0.04f, false);

        stainlessMaterial = CreateMaterial(shader, "AISI 304 Brushed Stainless Steel", stainlessTexture,
            new Color(0.78f, 0.82f, 0.84f, 1f), 0.72f, 0.48f);
        beltMaterial = CreateMaterial(shader, "Food Grade Blue Polyurethane Belt", beltTexture,
            new Color(0.72f, 0.84f, 0.88f, 1f), 0.02f, 0.34f);
        driveMaterial = CreateMaterial(shader, "Powder Coated Conveyor Drive", driveTexture,
            new Color(0.76f, 0.79f, 0.81f, 1f), 0.32f, 0.4f);

        int renderersUpdated = 0;
        for (int i = 0; i < SmallConveyorNames.Length; i++)
        {
            GameObject conveyor = GameObject.Find(SmallConveyorNames[i]);
            if (conveyor == null)
            {
                Debug.LogWarning("Could not find small conveyor assembly '" + SmallConveyorNames[i] + "'.", this);
                continue;
            }

            Renderer[] renderers = conveyor.GetComponentsInChildren<Renderer>(true);
            for (int rendererIndex = 0; rendererIndex < renderers.Length; rendererIndex++)
            {
                Renderer target = renderers[rendererIndex];
                if (target == null)
                    continue;

                string partName = target.gameObject.name;
                string normalizedName = partName.ToLowerInvariant();
                Material finish = normalizedName.Contains("belt") || normalizedName.Contains("slat")
                    ? beltMaterial
                    : normalizedName.Contains("motor") || normalizedName.Contains("gearbox")
                        ? driveMaterial
                        : stainlessMaterial;

                Material[] materials = target.sharedMaterials;
                for (int materialIndex = 0; materialIndex < materials.Length; materialIndex++)
                    materials[materialIndex] = finish;
                target.sharedMaterials = materials;
                renderersUpdated++;
            }
        }

        if (renderersUpdated == 0)
            Debug.LogWarning("No renderers were found under the small conveyor assemblies; no materials were changed.", this);
    }

    private static Material CreateMaterial(Shader shader, string materialName, Texture2D texture, Color tint, float metallic, float smoothness)
    {
        var material = new Material(shader)
        {
            name = materialName,
            enableInstancing = true
        };
        if (material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", texture);
        if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", texture);
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", tint);
        if (material.HasProperty("_Color")) material.SetColor("_Color", tint);
        if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", metallic);
        if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", smoothness);
        if (material.HasProperty("_Glossiness")) material.SetFloat("_Glossiness", smoothness);
        return material;
    }

    private static Texture2D CreateSurfaceTexture(string textureName, Color baseColor, float grainStrength, float fineNoiseStrength, bool brushed)
    {
        const int size = 256;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, true)
        {
            name = textureName,
            wrapMode = TextureWrapMode.Repeat,
            filterMode = FilterMode.Trilinear,
            anisoLevel = 4
        };
        var pixels = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float fineNoise = HashNoise(x, y) - 0.5f;
                float grain = brushed
                    ? (Mathf.Sin(y * 1.73f + Mathf.Sin(y * 0.11f) * 2f) * 0.5f)
                    : Mathf.Sin(x * 0.22f + y * 0.07f) * 0.5f;
                float modulation = 1f + grain * grainStrength + fineNoise * fineNoiseStrength;
                pixels[y * size + x] = new Color(
                    Mathf.Clamp01(baseColor.r * modulation),
                    Mathf.Clamp01(baseColor.g * modulation),
                    Mathf.Clamp01(baseColor.b * modulation),
                    1f);
            }
        }
        texture.SetPixels(pixels);
        texture.Apply(true, false);
        return texture;
    }

    private static float HashNoise(int x, int y)
    {
        unchecked
        {
            int hash = x * 374761393 + y * 668265263;
            hash = (hash ^ (hash >> 13)) * 1274126177;
            hash ^= hash >> 16;
            return (hash & 0x00ffffff) / 16777215f;
        }
    }

    private void OnDestroy()
    {
        if (stainlessMaterial != null) Destroy(stainlessMaterial);
        if (beltMaterial != null) Destroy(beltMaterial);
        if (driveMaterial != null) Destroy(driveMaterial);
        if (stainlessTexture != null) Destroy(stainlessTexture);
        if (beltTexture != null) Destroy(beltTexture);
        if (driveTexture != null) Destroy(driveTexture);
    }
}
