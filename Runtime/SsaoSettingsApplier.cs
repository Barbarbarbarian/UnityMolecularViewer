// Editor-only bridge: writes the viewer's SSAO radius/intensity into the SSAO
// renderer feature of the project's URP renderer assets, so the controller
// Inspector is the single tuning surface. URP 14 keeps ScreenSpaceAmbientOcclusion
// and its settings internal, so the features are located by duck-typing their
// serialized m_Settings (float Radius + Intensity) instead of referencing URP
// assemblies — this survives URP patch upgrades and works in play mode too
// (asset edits from play mode persist).
#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

namespace MolecularViewer
{
    public static class SsaoSettingsApplier
    {
        /// <summary>Set Radius/Intensity on every SSAO renderer feature found in the
        /// project's renderer assets. Returns the number of features updated.</summary>
        public static int Apply(float radius, float intensity)
        {
            int touched = 0;
            foreach (var guid in AssetDatabase.FindAssets("t:ScriptableRendererData"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var data = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<Object>(path);
                if (data == null) continue;
                var features = new SerializedObject(data).FindProperty("m_RendererFeatures");
                if (features == null || !features.isArray) continue;
                for (int i = 0; i < features.arraySize; i++)
                {
                    var feature = features.GetArrayElementAtIndex(i).objectReferenceValue;
                    if (feature == null) continue;
                    var settings = new SerializedObject(feature).FindProperty("m_Settings");
                    var radiusProp = settings?.FindPropertyRelative("Radius");
                    var intensityProp = settings?.FindPropertyRelative("Intensity");
                    if (radiusProp == null || intensityProp == null ||
                        radiusProp.propertyType != SerializedPropertyType.Float ||
                        intensityProp.propertyType != SerializedPropertyType.Float)
                        continue; // not the SSAO feature
                    radiusProp.floatValue = Mathf.Max(0.01f, radius);
                    intensityProp.floatValue = Mathf.Clamp(intensity, 0f, 4f);
                    settings.serializedObject.ApplyModifiedProperties();
                    EditorUtility.SetDirty(feature);
                    touched++;
                }
            }
            if (touched > 0) AssetDatabase.SaveAssets(); // keep the .asset on disk in sync with the apply
            return touched;
        }
    }
}
#endif
