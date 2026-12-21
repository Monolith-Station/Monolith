using Content.Client.Eye;
using Content.Shared.SurveillanceCamera;
using Robust.Client.GameObjects;
using Robust.Client.UserInterface;

namespace Content.Client.SurveillanceCamera.UI;

public sealed class SurveillanceCameraMonitorBoundUserInterface : BoundUserInterface
{
    private readonly EyeLerpingSystem _eyeLerpingSystem;
    private readonly SurveillanceCameraMonitorSystem _surveillanceCameraMonitorSystem;

    [ViewVariables]
    private SurveillanceCameraMonitorWindow? _window;

    [ViewVariables]
    private EntityUid? _currentCamera;
    private SurveillanceCameraMonitorUiState? _pendingCamera; // Mono

    public SurveillanceCameraMonitorBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
    {
        _eyeLerpingSystem = EntMan.System<EyeLerpingSystem>();
        _surveillanceCameraMonitorSystem = EntMan.System<SurveillanceCameraMonitorSystem>();
    }

    protected override void Open()
    {
        base.Open();

        _window = this.CreateWindow<SurveillanceCameraMonitorWindow>();

        _window.CameraSelected += OnCameraSelected;
        _window.SubnetOpened += OnSubnetRequest;
        _window.CameraRefresh += OnCameraRefresh;
        _window.SubnetRefresh += OnSubnetRefresh;
        _window.CameraSwitchTimer += OnCameraSwitchTimer;
        _window.CameraDisconnect += OnCameraDisconnect;
    }

    private void OnCameraSelected(string address)
    {
        SendMessage(new SurveillanceCameraMonitorSwitchMessage(address));
    }

    private void OnSubnetRequest(string subnet)
    {
        SendMessage(new SurveillanceCameraMonitorSubnetRequestMessage(subnet));
    }

    private void OnCameraSwitchTimer()
    {
        _surveillanceCameraMonitorSystem.AddTimer(Owner, _window!.OnSwitchTimerComplete);
    }

    private void OnCameraRefresh()
    {
        SendMessage(new SurveillanceCameraRefreshCamerasMessage());
    }

    private void OnSubnetRefresh()
    {
        SendMessage(new SurveillanceCameraRefreshSubnetsMessage());
    }

    private void OnCameraDisconnect()
    {
        SendMessage(new SurveillanceCameraDisconnectMessage());
    }

    // Mono
    protected override void UpdateState(BoundUserInterfaceState state)
    {
        if (_window == null || state is not SurveillanceCameraMonitorUiState cast)
        {
            return;
        }

        _pendingCamera = cast.ActiveCamera == null ? null : cast;
        _window.RetryCamera = null;
        if (TryApplyCamera())
            return;

        if (_currentCamera is { } previous)
        {
            _surveillanceCameraMonitorSystem.RemoveTimer(Owner);
            _eyeLerpingSystem.RemoveEye(previous);
            _currentCamera = null;
        }

        _window.UpdateState(null, cast.Subnets, cast.ActiveAddress, cast.ActiveSubnet, cast.Cameras);
        if (_pendingCamera != null)
            _window.RetryCamera = TryApplyCamera;
    }

    // Mono
    private bool TryApplyCamera()
    {
        if (_window == null || _pendingCamera is not { } state || state.ActiveCamera is not { } camera ||
            !EntMan.TryGetEntity(camera, out var active) || active == null ||
            !EntMan.TryGetComponent<EyeComponent>(active, out var eye) || eye.Eye == null)
            return false;

        if (_currentCamera != active)
        {
            if (_currentCamera is { } previous)
                _eyeLerpingSystem.RemoveEye(previous);
            _eyeLerpingSystem.AddEye(active.Value, eye);
            _currentCamera = active;
        }

        _pendingCamera = null;
        _window.RetryCamera = null;
        _window.UpdateState(eye.Eye, state.Subnets, state.ActiveAddress, state.ActiveSubnet, state.Cameras);
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        // Mono Start
        _pendingCamera = null;
        if (_window != null)
            _window.RetryCamera = null;
        // Mono End
        base.Dispose(disposing);

        if (_currentCamera != null)
        {
            _surveillanceCameraMonitorSystem.RemoveTimer(Owner); // Mono
            _eyeLerpingSystem.RemoveEye(_currentCamera.Value);
            _currentCamera = null;
        }

        if (disposing)
        {
            _window?.Dispose();
        }
    }
}
