using BepInEx;

namespace Compatibility.Tests
{
    /// <summary>只用于验证第三方插件原件不会被移动或改写。无需在游戏里加载。</summary>
    [BepInPlugin("test.keep.plugin", "Keep user plugin", "1.0.0")]
    public sealed class KeepUserPlugin : BaseUnityPlugin { }
}
