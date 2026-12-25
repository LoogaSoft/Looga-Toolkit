using System.IO;
using UnityEditor;
using UnityEditor.ProjectWindowCallback;
using UnityEngine;

namespace LoogaSoft.Tools.Editor
{
    public class CreateEditorAsmDef
    {
        [MenuItem("Assets/Create/Scripting/Editor Assembly Definition", priority = 24)]
        public static void CreateAsset()
        {
            ProjectWindowUtil.StartNameEditingIfProjectWindowExists(
#if UNITY_6000_7_OR_NEWER
                EntityId.None,
#else
                0,
#endif
                ScriptableObject.CreateInstance<DoCreateEditorAssemblyDefinition>(),
                "NewEditorAsmDef.asmdef",
                EditorGUIUtility.IconContent("AssemblyDefinitionAsset Icon").image as Texture2D,
                null
            );
        }
    }

    // Unity 6.7 replaces EndNameEditAction with AssetCreationEndAction, which gives an entity ID.
#if UNITY_6000_7_OR_NEWER
    public class DoCreateEditorAssemblyDefinition : AssetCreationEndAction
    {
        public override void Action(EntityId entityId, string pathName, string resourceFile)
#else
    public class DoCreateEditorAssemblyDefinition : EndNameEditAction
    {
        public override void Action(int instanceId, string pathName, string resourceFile)
#endif
        {
            string fileName = Path.GetFileNameWithoutExtension(pathName);

            string jsonContent = $@"{{
            ""name"": ""{fileName}"",
            ""references"": [],
            ""includePlatforms"": [""Editor""],
            ""excludePlatforms"": [],
            ""allowUnsafeCode"": false,
            ""overrideReferences"": false,
            ""precompiledReferences"": [],
            ""autoReferenced"": true,
            ""defineConstraints"": [],
            ""versionDefines"": [],
            ""noEngineReferences"": false
            }}";

            File.WriteAllText(pathName, jsonContent, System.Text.Encoding.UTF8);
            AssetDatabase.ImportAsset(pathName);

            Object obj = AssetDatabase.LoadAssetAtPath(pathName, typeof(Object));
            ProjectWindowUtil.ShowCreatedAsset(obj);
        }
    }
}