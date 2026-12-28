using Content.Shared._KS14.Packets.BUI;
using Robust.Client.UserInterface;

namespace Content.Client._KS14.Packets.UI
{
    public sealed partial class ExecutorBoundUserInterface : BoundUserInterface
    {
        [ViewVariables]
        private ExecutorMenu? _menu;

        private string? _lastSubmitted;

        public ExecutorBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
        {
            IoCManager.InjectDependencies(this);
        }

        protected override void Open()
        {
            base.Open();
            _menu = this.CreateWindow<ExecutorMenu>();

            _menu.OnExecutionButton += OnExecute;
            _menu.OnLoadButton += OnLoad;
            _menu.OnTerminateButton += OnTerminate;

            _menu.Input.OnMouseExited += _ => SaveCode();
            _menu.BeforeClose += SaveCode;
        }

        private void OnExecute()
        {
            if (_menu is not { CanSave: true } menu)
                return;

            _lastSubmitted = menu.Source;
            SendMessage(new StartExecutionMessage(menu.Source));
        }

        private void OnLoad()
        {
            SendMessage(new ExecutorRequestCallsInfoMessage());
        }

        private void OnTerminate()
        {
            SendMessage(new TerminateExecutorMessage());
        }


        protected override void UpdateState(BoundUserInterfaceState state)
        {
            base.UpdateState(state);
            if (state is not ExecutorBoundUserInterfaceState rState)
                return;

            _menu?.UpdateState(rState);

            foreach (var widget in rState.Widgets)
            {
                InitWidget(widget);
            }
        }

        protected override void ReceiveMessage(BoundUserInterfaceMessage message)
        {
            if (_menu == null)
                return;

            switch (message)
            {
                case LogExecutorMessage cast:
                    _menu.WriteLog(cast.Log);
                    break;
                case ExecutorRequestCallsInfoMessage info:
                    _menu.UpdateDefinitions(info.Calls);
                    break;
                case WidgetSendMessage widget:
                    InitWidget(widget.Widget);
                    break;
                case WidgetUpdateElementMessage update:
                    UpdateWidgetElement(update.Element);
                    break;
            }
        }

        private void SaveCode()
        {
            if (_menu is not { HasEdited: true, CanSave: true } menu || menu.Source == _lastSubmitted)
                return;

            _lastSubmitted = menu.Source;
            SendMessage(new SaveExecutorCommandMessage(menu.Source));
        }
    }
}
