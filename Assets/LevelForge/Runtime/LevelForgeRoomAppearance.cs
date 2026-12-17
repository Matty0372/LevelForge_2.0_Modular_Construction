using UnityEngine;

namespace LevelForgeDemo
{
    // Appearance is serialized with the scene. Materials are instance overrides,
    // and the original prefab assets are never edited by LevelForge.
    public enum LevelForgeThemePreset { Classic, Medieval, Industrial, SciFi, Custom }

    [DisallowMultipleComponent]
    public sealed class LevelForgeRoomAppearance : MonoBehaviour
    {
        public LevelForgeThemePreset preset = LevelForgeThemePreset.Classic;
        public Color floorColor = new Color(0.28f, 0.46f, 0.49f);
        public Color wallColor = new Color(0.52f, 0.56f, 0.65f);
        public Color doorColor = new Color(0.86f, 0.53f, 0.20f);
        public Color propColor = new Color(0.29f, 0.76f, 0.62f);
        public bool includePrefabInstances = true;
    }
}
