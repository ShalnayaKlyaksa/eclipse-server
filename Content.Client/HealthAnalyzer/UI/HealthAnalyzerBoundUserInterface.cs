using Content.Client._Eclipse.AdvancedHealth;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.MedicalScanner;
using JetBrains.Annotations;
using Robust.Client.Player;
using Robust.Client.UserInterface;
using Robust.Shared.IoC;

namespace Content.Client.HealthAnalyzer.UI
{
    [UsedImplicitly]
    public sealed class HealthAnalyzerBoundUserInterface : BoundUserInterface
    {
        [ViewVariables]
        private HealthAnalyzerWindow? _window;

        // For advanced-health patients the scanner opens the neurochip status menu instead.
        private AdvancedHealthStatusWindow? _advancedWindow;
        private NetEntity? _requestedPatient;
        private NetEntity? _shownPatient;

        public HealthAnalyzerBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
        {
        }

        protected override void ReceiveMessage(BoundUserInterfaceMessage message)
        {
            if (message is HealthAnalyzerScanStartedMessage started)
            {
                _requestedPatient = started.Patient;
                return;
            }

            if (message is not HealthAnalyzerScannedUserMessage cast)
                return;

            // The server marks advanced-health patients by filling in the advanced fields; this is
            // authoritative and avoids client-side replication timing issues.
            var isAdvanced = cast.State.AdvancedBodyParts != null || cast.State.AdvancedBloodVolume != null;

            if (isAdvanced)
            {
                var active = cast.State.ScanMode != false;
                if (!active || _shownPatient != cast.State.TargetEntity)
                {
                    _advancedWindow?.Close();
                    _advancedWindow = null;
                    _shownPatient = null;
                }

                // Only a deliberate scan opens the window. Periodic updates continue in the background.
                if (cast.State.TargetEntity is not { } net || _requestedPatient != net)
                    return;

                if (!active)
                {
                    _requestedPatient = null;
                    return;
                }

                if (!EntMan.TryGetEntity(net, out var patient)
                    || IoCManager.Resolve<IPlayerManager>().LocalEntity is not { } medic)
                    return;

                _requestedPatient = null;
                if (_advancedWindow is { IsOpen: true })
                    return;

                _advancedWindow = new AdvancedHealthStatusWindow(patient.Value, medic);
                _shownPatient = net;
                _advancedWindow.Open();
                return;
            }

            _requestedPatient = null;
            _advancedWindow?.Close();
            _advancedWindow = null;
            _shownPatient = null;
            _window ??= this.CreateWindow<HealthAnalyzerWindow>();
            _window.Title = EntMan.GetComponent<MetaDataComponent>(Owner).EntityName;
            _window.Populate(cast);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing)
                return;

            _window?.Dispose();
            _advancedWindow?.Close();
            _advancedWindow = null;
        }
    }
}
