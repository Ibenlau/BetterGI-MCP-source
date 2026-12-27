namespace BetterGenshinImpact.ViewModel.Pages;

public partial class ScriptControlViewModel
{
    /// <summary>控制口要用配置组，而用户还没打开过调度器页面时，先读进来</summary>
    internal void EnsureGroupsRead()
    {
        if (ScriptGroups.Count == 0)
        {
            ReadScriptGroup();
        }
    }
}
