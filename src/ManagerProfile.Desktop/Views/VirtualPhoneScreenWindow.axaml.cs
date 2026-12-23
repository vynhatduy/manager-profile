using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using ManagerProfile.Desktop.ViewModels;

namespace ManagerProfile.Desktop.Views;

public partial class VirtualPhoneScreenWindow : Window
{
    private const double SwipeThresholdPixels = 12.0;

    private VirtualPhoneScreenViewModel? _vm;
    private Bitmap? _currentBitmap;
    private Point? _pressDevicePoint;
    private DateTimeOffset _pressTimestamp;

    public VirtualPhoneScreenWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Closed += OnWindowClosed;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _vm = null;
        }

        if (DataContext is VirtualPhoneScreenViewModel vm)
        {
            _vm = vm;
            vm.PropertyChanged += OnViewModelPropertyChanged;
            UpdateScreenBitmap(vm.ScreenPngBytes);
            _ = vm.RefreshScreenAndStateAsync();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VirtualPhoneScreenViewModel.ScreenPngBytes) && _vm is not null)
        {
            UpdateScreenBitmap(_vm.ScreenPngBytes);
        }
    }

    private void UpdateScreenBitmap(byte[]? pngBytes)
    {
        if (pngBytes is null || pngBytes.Length == 0)
        {
            return;
        }

        try
        {
            using var ms = new MemoryStream(pngBytes, writable: false);
            var next = new Bitmap(ms);
            var prev = _currentBitmap;
            _currentBitmap = next;
            ScreenImage.Source = next;
            prev?.Dispose();
        }
        catch
        {
            // Ignore malformed frame safely during shutdown transitions.
        }
    }

    private void OnScreenPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null || !e.GetCurrentPoint(ScreenImage).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var point = MapToDeviceCoordinates(e.GetPosition(ScreenImage));
        if (point.HasValue)
        {
            _pressDevicePoint = point.Value;
            _pressTimestamp = DateTimeOffset.UtcNow;
            e.Pointer.Capture(ScreenImage);
        }
    }

    private async void OnScreenPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_vm is null || !_pressDevicePoint.HasValue)
        {
            return;
        }

        var start = _pressDevicePoint.Value;
        _pressDevicePoint = null;
        e.Pointer.Capture(null);

        var end = MapToDeviceCoordinates(e.GetPosition(ScreenImage)) ?? start;
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var distance = Math.Sqrt((dx * dx) + (dy * dy));

        if (distance < SwipeThresholdPixels)
        {
            await _vm.SendTapAsync((int)Math.Round(start.X), (int)Math.Round(start.Y)).ConfigureAwait(true);
        }
        else
        {
            var durationMs = Math.Clamp((int)(DateTimeOffset.UtcNow - _pressTimestamp).TotalMilliseconds, 120, 1200);
            await _vm.SendSwipeAsync(
                (int)Math.Round(start.X),
                (int)Math.Round(start.Y),
                (int)Math.Round(end.X),
                (int)Math.Round(end.Y),
                durationMs).ConfigureAwait(true);
        }
    }

    private async void OnQuickTextKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _vm is not null)
        {
            e.Handled = true;
            await _vm.SendTextAsync().ConfigureAwait(true);
        }
    }

    private Point? MapToDeviceCoordinates(Point controlPoint)
    {
        if (_vm is null || _currentBitmap is null)
        {
            return null;
        }

        var controlW = ScreenImage.Bounds.Width;
        var controlH = ScreenImage.Bounds.Height;
        var imgW = _currentBitmap.PixelSize.Width;
        var imgH = _currentBitmap.PixelSize.Height;

        if (controlW <= 0 || controlH <= 0 || imgW <= 0 || imgH <= 0)
        {
            return null;
        }

        // Compute actual rendered rectangle for Stretch="Uniform".
        var scale = Math.Min(controlW / imgW, controlH / imgH);
        var renderedW = imgW * scale;
        var renderedH = imgH * scale;
        var offsetX = (controlW - renderedW) / 2.0;
        var offsetY = (controlH - renderedH) / 2.0;

        var localX = controlPoint.X - offsetX;
        var localY = controlPoint.Y - offsetY;
        if (localX < 0 || localY < 0 || localX > renderedW || localY > renderedH)
        {
            return null;
        }

        var normX = localX / renderedW;
        var normY = localY / renderedH;
        var deviceX = Math.Clamp(normX * _vm.DeviceScreenWidth, 0, Math.Max(0, _vm.DeviceScreenWidth - 1));
        var deviceY = Math.Clamp(normY * _vm.DeviceScreenHeight, 0, Math.Max(0, _vm.DeviceScreenHeight - 1));
        return new Point(deviceX, deviceY);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _vm.Dispose();
            _vm = null;
        }

        ScreenImage.Source = null;
        _currentBitmap?.Dispose();
        _currentBitmap = null;
    }
}
