using Windows.Devices.Radios;

namespace TaskbarTools.Core.Toggles;

/// <summary>Bluetooth or Wi-Fi radio on/off via Windows.Devices.Radios (like in the Action Center).</summary>
internal sealed class RadioToggle(QuickToggleKind kind) : QuickToggle, IDisposable
{
    private Radio? _radio;
    private bool _accessRequested;

    public override QuickToggleKind Kind => kind;

    public override string Name => kind == QuickToggleKind.Bluetooth ? "Bluetooth" : "Wi-Fi";

    public override string Description => kind == QuickToggleKind.Bluetooth ? "Turn the Bluetooth radio on/off" : "Turn the Wi-Fi radio on/off";

    public override string Glyph => kind == QuickToggleKind.Bluetooth ? "" : "";

    // Once the radio is resolved, Radio.StateChanged pushes updates directly.
    public override bool NeedsPolling => _radio is null;

    protected override async Task<bool?> ReadAsync()
    {
        var radio = await GetRadioAsync();
        return radio is null ? null : radio.State == RadioState.On;
    }

    protected override async Task<bool> WriteAsync(bool on)
    {
        var radio = await GetRadioAsync();
        if (radio is null) return false;

        if (!_accessRequested)
        {
            _accessRequested = true;
            var access = await Radio.RequestAccessAsync();
            if (access != RadioAccessStatus.Allowed) return false;
        }

        return await radio.SetStateAsync(on ? RadioState.On : RadioState.Off) == RadioAccessStatus.Allowed;
    }

    private async Task<Radio?> GetRadioAsync()
    {
        if (_radio is not null) return _radio;
        var wanted = kind == QuickToggleKind.Bluetooth ? RadioKind.Bluetooth : RadioKind.WiFi;
        _radio = (await Radio.GetRadiosAsync()).FirstOrDefault(r => r.Kind == wanted);
        if (_radio is not null) _radio.StateChanged += OnStateChanged;
        return _radio;
    }

    private void OnStateChanged(Radio sender, object args) => SetState(sender.State == RadioState.On);

    public void Dispose()
    {
        if (_radio is not null) _radio.StateChanged -= OnStateChanged;
    }
}
