using System;
using System.IO;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service.Control;
using BetterGenshinImpact.Service.I18n;
using Microsoft.Extensions.Logging;
using Wpf.Ui.Violeta.Controls;

namespace BetterGenshinImpact.Core.Script;

/// <summary>
/// 给 MCP 控制口用的导入。上面的官方导入会先删掉目标文件夹，这里只添不删
/// </summary>
public partial class ScriptRepoUpdater
{
    /// <summary>用户选的仓库渠道的地址。选了“自定义”又没填时为 null</summary>
    internal static string? GetRepoUrl(ScriptConfig scriptConfig) => ResolveRepoUrl(scriptConfig);

    /// <summary>
    /// 把仓库里的一个文件夹添加到用户文件夹，并记为已订阅。
    /// 先放进临时文件夹，要添加的那一刻再看用户有没有自己的路线，有就不动，也不记订阅：记了以后，官方的更新会清空它
    /// </summary>
    /// <param name="path">仓库里的路径，如 pathing/矿物</param>
    /// <returns>是否添加了。用户已经有自己的路线，或仓库里没有这个文件夹时为 false</returns>
    internal async Task<bool> AddRouteFolderAsync(string path)
    {
        var (first, remainingPath) = GetFirstFolderAndRemainingPath(path);
        var destPath = Path.Combine(PathMapper[first], remainingPath);
        var tempPath = Path.Combine(ReposTempPath, $"add-{Guid.NewGuid():N}");

        await _repoWriteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            CheckoutPath(FindCenterRepoPath(), path, tempPath);
            if (!Directory.Exists(tempPath) || !RouteFolder.IsMissing(destPath))
            {
                return false;
            }

            DealWithIconFolder(tempPath);
            RouteFolder.AddTo(tempPath, destPath);
            AddSubscribedPathsForCurrentRepo([path]);
            UpdateSubscribedScriptPaths();
        }
        finally
        {
            _repoWriteLock.Release();
            try
            {
                DirectoryHelper.DeleteReadOnlyDirectory(tempPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(exception, "清理临时文件夹失败：{Path}", tempPath);
            }
        }

        UIDispatcherHelper.Invoke(() => Toast.Success(I18nText.T("脚本订阅链接导入完成")));
        return true;
    }
}
