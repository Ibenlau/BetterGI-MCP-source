using System.Collections.Generic;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Recognition.ONNX;
using BetterGenshinImpact.ViewModel.Pages.View;

namespace BetterGenshinImpact.Service.Control;

/// <summary>推理设置里点“重启”时，正在录制的先问一句再重启。其余和官方一样</summary>
internal sealed class RecordingInferenceInteraction : IInferenceSettingsInteraction
{
    private readonly InferenceSettingsInteraction _official = new();

    public Task<bool> ConfirmDownloadAsync(IReadOnlyList<RuntimeDownloadPackage> packages, bool dependencies) =>
        _official.ConfirmDownloadAsync(packages, dependencies);

    public Task<bool> ConfirmRestartAsync(string pending, string validationHint, string currentEngine, bool interruptsTask) =>
        _official.ConfirmRestartAsync(pending, validationHint, currentEngine, interruptsTask);

    public void Restart()
    {
        if (RecordingService.Instance.ConfirmExit())
        {
            _official.Restart();
        }
    }
}
