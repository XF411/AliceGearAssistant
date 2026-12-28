namespace AliceGearAssistant.Launcher
{
    public enum LoaderState
    {
        /// <summary>没装 BepInEx。</summary>
        None,
        /// <summary>有 BepInEx 5，能用，不动它。</summary>
        Good,
        /// <summary>有 BepInEx 5，但缺文件或被关掉了，补齐就能用。</summary>
        Broken,
        /// <summary>有别的东西占着，不敢动。</summary>
        Conflict,
    }
}
