using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

public static class ControlPanelUrpMaterialSetup
{
    private const string MaterialFolder = "Assets/Materials/ControlPanelURP";
    private const string FbxAssetPath = "Assets/BlenderPneumaticControlElements/S7_1500_Conveyor_Panel.fbx";

    private struct MatSpec
    {
        public Color BaseColor;
        public float Metallic;
        public float Smoothness;
        public float ClearCoat;
        public Color Emission;

        public MatSpec(Color baseColor, float metallic, float smoothness, float clearCoat = 0f, Color? emission = null)
        {
            BaseColor = baseColor;
            Metallic = metallic;
            Smoothness = smoothness;
            ClearCoat = clearCoat;
            Emission = emission ?? Color.black;
        }
    }

    private static readonly Dictionary<string, MatSpec> Specs = new Dictionary<string, MatSpec>
    {
        { "Mat_Cabinet_RAL7035",        new MatSpec(new Color(0.71f, 0.73f, 0.75f, 1f), 0.22f, 0.60f, 0.10f) },
        { "Mat_Cabinet_Gasket_Hinge",   new MatSpec(new Color(0.045f, 0.05f, 0.055f, 1f), 0.25f, 0.45f) },
        { "Mat_Subpanel_RAL2004_Orange",new MatSpec(new Color(0.85f, 0.30f, 0.02f, 1f), 0.15f, 0.65f, 0.12f) },
        { "Mat_Galvanized_DIN_Rail",    new MatSpec(new Color(0.80f, 0.82f, 0.85f, 1f), 0.95f, 0.76f) },
        { "Mat_Chrome_Terminal_Screw",  new MatSpec(new Color(0.90f, 0.91f, 0.93f, 1f), 0.98f, 0.86f) },
        { "Mat_Copper_Busbar",          new MatSpec(new Color(0.86f, 0.40f, 0.16f, 1f), 0.96f, 0.80f) },
        { "Mat_Nickel_Cable_Gland",     new MatSpec(new Color(0.78f, 0.80f, 0.83f, 1f), 0.94f, 0.78f) },
        { "Mat_Panduit_Duct_Gray",      new MatSpec(new Color(0.25f, 0.27f, 0.30f, 1f), 0.04f, 0.54f) },
        { "Mat_Panduit_Cover_Gray",     new MatSpec(new Color(0.31f, 0.33f, 0.36f, 1f), 0.04f, 0.58f) },
        { "Mat_Siemens_Anthracite",     new MatSpec(new Color(0.085f, 0.10f, 0.115f, 1f), 0.06f, 0.62f) },
        { "Mat_Siemens_Front_Gray",     new MatSpec(new Color(0.18f, 0.20f, 0.225f, 1f), 0.05f, 0.62f) },
        { "Mat_Siemens_Petrol_Accent",    new MatSpec(new Color(0.00f, 0.44f, 0.52f, 1f), 0.08f, 0.72f) },
        { "Mat_SIRIUS_Light_Gray",      new MatSpec(new Color(0.68f, 0.70f, 0.72f, 1f), 0.04f, 0.62f) },
        { "Mat_SIRIUS_Recess_Dark",     new MatSpec(new Color(0.11f, 0.12f, 0.14f, 1f), 0.05f, 0.55f) },
        { "Mat_Safety_Relay_Yellow",    new MatSpec(new Color(0.94f, 0.74f, 0.03f, 1f), 0.04f, 0.66f) },
        { "Mat_SITOP_Aluminum",         new MatSpec(new Color(0.78f, 0.80f, 0.82f, 1f), 0.90f, 0.76f) },
        { "Mat_HMI_Bezel_Dark",         new MatSpec(new Color(0.065f, 0.075f, 0.085f, 1f), 0.18f, 0.68f) },
        { "Mat_Engraved_Plate_Black",   new MatSpec(new Color(0.03f, 0.03f, 0.035f, 1f), 0.05f, 0.65f) },
        { "Mat_Engraved_Text_White",    new MatSpec(new Color(0.92f, 0.93f, 0.95f, 1f), 0.00f, 0.60f) },
        { "Mat_Terminal_Gray",          new MatSpec(new Color(0.52f, 0.54f, 0.56f, 1f), 0.02f, 0.55f) },
        { "Mat_Terminal_0V_Blue",       new MatSpec(new Color(0.04f, 0.34f, 0.78f, 1f), 0.02f, 0.55f) },
        { "Mat_Terminal_PE_Green",      new MatSpec(new Color(0.12f, 0.62f, 0.18f, 1f), 0.02f, 0.55f) },
        { "Mat_Terminal_24V_Red",       new MatSpec(new Color(0.76f, 0.10f, 0.10f, 1f), 0.02f, 0.55f) },
        { "Mat_Wire_Marker_Yellow",     new MatSpec(new Color(0.96f, 0.82f, 0.06f, 1f), 0.00f, 0.65f) },
        { "Mat_Wire_400VAC_Black",      new MatSpec(new Color(0.025f, 0.025f, 0.03f, 1f), 0.02f, 0.62f) },
        { "Mat_Wire_24VDC_Red",         new MatSpec(new Color(0.82f, 0.05f, 0.05f, 1f), 0.02f, 0.64f) },
        { "Mat_Wire_0VDC_Blue",         new MatSpec(new Color(0.04f, 0.28f, 0.80f, 1f), 0.02f, 0.64f) },
        { "Mat_Wire_Safety_Yellow",     new MatSpec(new Color(0.95f, 0.78f, 0.04f, 1f), 0.02f, 0.64f) },
        { "Mat_Wire_PLC_IO_Violet",     new MatSpec(new Color(0.42f, 0.14f, 0.68f, 1f), 0.02f, 0.64f) },
        { "Mat_Cable_PROFINET_Green",   new MatSpec(new Color(0.05f, 0.62f, 0.20f, 1f), 0.02f, 0.62f) },
        { "Mat_Wire_PE_GreenYellow",    new MatSpec(new Color(0.16f, 0.68f, 0.12f, 1f), 0.02f, 0.62f) },
        { "Mat_LED_Green_On",           new MatSpec(new Color(0.08f, 1.0f, 0.22f, 1f), 0.0f, 0.80f, 0f, new Color(0.36f, 4.5f, 0.99f, 1f)) },
        { "Mat_LED_Red_On",             new MatSpec(new Color(1.0f, 0.08f, 0.08f, 1f), 0.0f, 0.80f, 0f, new Color(4.5f, 0.36f, 0.36f, 1f)) },
        { "Mat_LED_Amber_On",           new MatSpec(new Color(1.0f, 0.68f, 0.04f, 1f), 0.0f, 0.80f, 0f, new Color(4.0f, 2.72f, 0.16f, 1f)) },
        { "Mat_S7_1500_OLED",           new MatSpec(new Color(0.04f, 0.32f, 0.50f, 1f), 0.0f, 0.90f, 0f, new Color(0.144f, 0.99f, 1.53f, 1f)) },
        { "Mat_HMI_KTP700_Display",     new MatSpec(new Color(0.05f, 0.20f, 0.34f, 1f), 0.0f, 0.92f, 0f, new Color(0.15f, 0.72f, 1.08f, 1f)) },
        { "Mat_SINAMICS_Chassis_Gray", new MatSpec(new Color(0.14f, 0.155f, 0.175f, 1f), 0.08f, 0.64f) },
        { "Mat_VFD_Heatsink_Alum",     new MatSpec(new Color(0.64f, 0.67f, 0.70f, 1f), 0.92f, 0.72f) },
        { "Mat_VFD_IOP2_LCD",          new MatSpec(new Color(0.08f, 0.36f, 0.30f, 1f), 0.00f, 0.92f, 0f, new Color(0.224f, 1.248f, 0.992f, 1f)) },
    };

    [MenuItem("Tools/Control Panel/Rebuild URP Materials & Assign to FBX")]
    public static void RebuildAndAssign()
    {
        Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
        if (urpLit == null)
        {
            Debug.LogError("Universal Render Pipeline/Lit shader not found. Ensure URP is installed and active.");
            return;
        }

        if (!AssetDatabase.IsValidFolder("Assets/Materials"))
        {
            Directory.CreateDirectory("Assets/Materials");
        }
        if (!AssetDatabase.IsValidFolder(MaterialFolder))
        {
            Directory.CreateDirectory(MaterialFolder);
        }

        var createdMaterials = new Dictionary<string, Material>();

        foreach (var kvp in Specs)
        {
            string matName = kvp.Key;
            MatSpec spec = kvp.Value;
            string matPath = $"{MaterialFolder}/{matName}.mat";

            Material mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (mat == null)
            {
                mat = new Material(urpLit);
                AssetDatabase.CreateAsset(mat, matPath);
            }
            else
            {
                mat.shader = urpLit;
            }

            mat.SetColor("_BaseColor", spec.BaseColor);
            mat.SetFloat("_Metallic", spec.Metallic);
            mat.SetFloat("_Smoothness", spec.Smoothness);

            if (mat.HasProperty("_ClearCoatMask"))
            {
                mat.SetFloat("_ClearCoatMask", spec.ClearCoat);
            }

            bool hasEmission = spec.Emission.maxColorComponent > 0.001f;
            if (hasEmission)
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", spec.Emission);
            }
            else
            {
                mat.DisableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", Color.black);
            }

            EditorUtility.SetDirty(mat);
            createdMaterials[matName] = mat;
        }

        ModelImporter importer = AssetImporter.GetAtPath(FbxAssetPath) as ModelImporter;
        if (importer != null)
        {
            importer.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            importer.materialLocation = ModelImporterMaterialLocation.External;
            importer.SaveAndReimport();

            foreach (var kvp in createdMaterials)
            {
                string externalMatPath = $"{Path.GetDirectoryName(FbxAssetPath)}/Materials/{kvp.Key}.mat";
                Material extMat = AssetDatabase.LoadAssetAtPath<Material>(externalMatPath);
                if (extMat != null)
                {
                    extMat.shader = urpLit;
                    extMat.SetColor("_BaseColor", kvp.Value.GetColor("_BaseColor"));
                    extMat.SetFloat("_Metallic", kvp.Value.GetFloat("_Metallic"));
                    extMat.SetFloat("_Smoothness", kvp.Value.GetFloat("_Smoothness"));
                    if (kvp.Value.IsKeywordEnabled("_EMISSION"))
                    {
                        extMat.EnableKeyword("_EMISSION");
                        extMat.SetColor("_EmissionColor", kvp.Value.GetColor("_EmissionColor"));
                    }
                    EditorUtility.SetDirty(extMat);
                }
            }
        }
        else
        {
            Debug.LogWarning($"FBX not found at '{FbxAssetPath}'. Generated URP materials in '{MaterialFolder}'.");
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("Control Panel URP materials updated successfully.");
    }
}