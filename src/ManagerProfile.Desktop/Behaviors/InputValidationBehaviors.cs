using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ManagerProfile.Desktop.Services;

namespace ManagerProfile.Desktop.Behaviors;

/// <summary>
/// Attached Avalonia behaviors that reject invalid characters during typing/pasting
/// and prevent <see cref="NumericUpDown"/> from showing raw binding validation errors when cleared.
/// </summary>
public sealed class InputValidationBehaviors
{
    public static readonly AttachedProperty<NumericInputMode> NumericModeProperty =
        AvaloniaProperty.RegisterAttached<InputValidationBehaviors, Control, NumericInputMode>(
            "NumericMode",
            defaultValue: NumericInputMode.None);

    private static readonly ConditionalWeakTable<TextBox, TextBoxState> HookedTextBoxes = new();
    private static readonly ConditionalWeakTable<NumericUpDown, NumericUpDownState> HookedNumericUpDowns = new();

    static InputValidationBehaviors()
    {
        NumericModeProperty.Changed.AddClassHandler<Control>(OnNumericModeChanged);
    }

    public static NumericInputMode GetNumericMode(Control element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.GetValue(NumericModeProperty);
    }

    public static void SetNumericMode(Control element, NumericInputMode value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(NumericModeProperty, value);
    }

    private static void OnNumericModeChanged(Control control, AvaloniaPropertyChangedEventArgs args)
    {
        var newMode = args.GetNewValue<NumericInputMode>();
        switch (control)
        {
            case TextBox textBox:
                ConfigureTextBox(textBox, newMode);
                break;
            case NumericUpDown numericUpDown:
                ConfigureNumericUpDown(numericUpDown, newMode);
                break;
        }
    }

    private static void ConfigureTextBox(TextBox textBox, NumericInputMode mode)
    {
        if (mode == NumericInputMode.None)
        {
            if (HookedTextBoxes.TryGetValue(textBox, out var existing))
            {
                textBox.RemoveHandler(InputElement.TextInputEvent, existing.TextInputHandler);
                textBox.RemoveHandler(TextBox.PastingFromClipboardEvent, existing.PasteHandler);
                HookedTextBoxes.Remove(textBox);
            }

            return;
        }

        if (HookedTextBoxes.TryGetValue(textBox, out var state))
        {
            state.Mode = mode;
            return;
        }

        var newState = new TextBoxState { Mode = mode };
        newState.TextInputHandler = (sender, e) => OnTextBoxTextInput(sender as TextBox, newState.Mode, e);
        newState.PasteHandler = (sender, e) => OnTextBoxPasting(sender as TextBox, newState.Mode, e);
        HookedTextBoxes.Add(textBox, newState);

        textBox.AddHandler(InputElement.TextInputEvent, newState.TextInputHandler, RoutingStrategies.Tunnel);
        textBox.AddHandler(TextBox.PastingFromClipboardEvent, newState.PasteHandler, RoutingStrategies.Tunnel);
    }

    private static void ConfigureNumericUpDown(NumericUpDown numericUpDown, NumericInputMode mode)
    {
        if (mode == NumericInputMode.None)
        {
            if (HookedNumericUpDowns.TryGetValue(numericUpDown, out var existing))
            {
                numericUpDown.TemplateApplied -= existing.TemplateAppliedHandler;
                numericUpDown.Loaded -= existing.LoadedHandler;
                numericUpDown.LostFocus -= existing.LostFocusHandler;
                HookedNumericUpDowns.Remove(numericUpDown);
            }

            return;
        }

        if (HookedNumericUpDowns.TryGetValue(numericUpDown, out var state))
        {
            state.Mode = mode;
            TryHookSpinnerTextBox(numericUpDown, mode);
            return;
        }

        var newState = new NumericUpDownState { Mode = mode };
        newState.TemplateAppliedHandler = (_, e) =>
        {
            if (e.NameScope.Find<TextBox>("PART_TextBox") is { } innerTextBox)
            {
                ConfigureTextBox(innerTextBox, newState.Mode);
            }
        };
        newState.LoadedHandler = (_, _) => TryHookSpinnerTextBox(numericUpDown, newState.Mode);
        newState.LostFocusHandler = (_, _) => NormalizeNumericUpDownOnBlur(numericUpDown, newState.Mode);

        HookedNumericUpDowns.Add(numericUpDown, newState);
        numericUpDown.TemplateApplied += newState.TemplateAppliedHandler;
        numericUpDown.Loaded += newState.LoadedHandler;
        numericUpDown.LostFocus += newState.LostFocusHandler;

        TryHookSpinnerTextBox(numericUpDown, mode);
    }

    private static void TryHookSpinnerTextBox(NumericUpDown numericUpDown, NumericInputMode mode)
    {
        var inner = numericUpDown.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
        if (inner is not null)
        {
            ConfigureTextBox(inner, mode);
        }
    }

    private static void OnTextBoxTextInput(TextBox? textBox, NumericInputMode mode, TextInputEventArgs e)
    {
        if (textBox is null || textBox.IsReadOnly || string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        var selStart = Math.Min(textBox.SelectionStart, textBox.SelectionEnd);
        var selLength = Math.Abs(textBox.SelectionEnd - textBox.SelectionStart);

        var allowed = mode switch
        {
            NumericInputMode.IntegerOnly => InputValidationHelper.IsDigitsOnly(e.Text),
            NumericInputMode.NonNegativeDecimal => InputValidationHelper.IsValidDecimalEdit(textBox.Text, selStart, selLength, e.Text),
            _ => true,
        };

        if (!allowed)
        {
            e.Handled = true;
        }
    }

    private static void OnTextBoxPasting(TextBox? textBox, NumericInputMode mode, RoutedEventArgs e)
    {
        if (textBox is null || textBox.IsReadOnly)
        {
            return;
        }

        var clipboard = TopLevel.GetTopLevel(textBox)?.Clipboard;
        if (clipboard is null)
        {
            e.Handled = true;
            return;
        }

        e.Handled = true;
        _ = PasteSanitizedAsync(textBox, clipboard, mode);
    }

    private static async Task PasteSanitizedAsync(TextBox textBox, Avalonia.Input.Platform.IClipboard clipboard, NumericInputMode mode)
    {
        string? raw;
        try
        {
            raw = await clipboard.TryGetTextAsync().ConfigureAwait(false);
        }
        catch
        {
            return;
        }

        if (string.IsNullOrEmpty(raw))
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            var existing = textBox.Text ?? string.Empty;
            var selStart = Math.Clamp(Math.Min(textBox.SelectionStart, textBox.SelectionEnd), 0, existing.Length);
            var selEnd = Math.Clamp(Math.Max(textBox.SelectionStart, textBox.SelectionEnd), selStart, existing.Length);
            var selLength = selEnd - selStart;

            if (!InputValidationHelper.TrySanitizeNumericText(raw.Trim(), mode, existing, selStart, selLength, out var sanitized))
            {
                return;
            }

            var updated = existing.Remove(selStart, selLength).Insert(selStart, sanitized);
            if (textBox.MaxLength > 0 && updated.Length > textBox.MaxLength)
            {
                var remainingSlots = textBox.MaxLength - (existing.Length - selLength);
                if (remainingSlots <= 0)
                {
                    return;
                }

                sanitized = sanitized[..Math.Min(sanitized.Length, remainingSlots)];
                updated = existing.Remove(selStart, selLength).Insert(selStart, sanitized);
            }

            textBox.Text = updated;
            var newCaret = selStart + sanitized.Length;
            textBox.CaretIndex = newCaret;
            textBox.SelectionStart = newCaret;
            textBox.SelectionEnd = newCaret;
        });
    }

    private static void NormalizeNumericUpDownOnBlur(NumericUpDown numericUpDown, NumericInputMode mode)
    {
        var min = numericUpDown.Minimum > decimal.MinValue ? numericUpDown.Minimum : 0m;
        var max = numericUpDown.Maximum < decimal.MaxValue ? numericUpDown.Maximum : decimal.MaxValue;
        var text = numericUpDown.Text?.Trim();

        decimal resolved;
        if (string.IsNullOrEmpty(text))
        {
            resolved = numericUpDown.Value.HasValue
                ? Math.Clamp(numericUpDown.Value.Value, min, max)
                : min;
        }
        else if (mode == NumericInputMode.IntegerOnly &&
                 decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedInt))
        {
            resolved = Math.Clamp(Math.Round(parsedInt, 0, MidpointRounding.AwayFromZero), min, max);
        }
        else if (mode == NumericInputMode.NonNegativeDecimal &&
                 decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedDec))
        {
            resolved = Math.Clamp(parsedDec, min, max);
        }
        else
        {
            resolved = numericUpDown.Value.HasValue
                ? Math.Clamp(numericUpDown.Value.Value, min, max)
                : min;
        }

        if (numericUpDown.Value != resolved)
        {
            numericUpDown.Value = resolved;
        }

        var formatted = mode == NumericInputMode.IntegerOnly
            ? resolved.ToString("0", CultureInfo.InvariantCulture)
            : resolved.ToString(CultureInfo.InvariantCulture);
        if (!string.Equals(numericUpDown.Text, formatted, StringComparison.Ordinal))
        {
            numericUpDown.Text = formatted;
        }

        DataValidationErrors.ClearErrors(numericUpDown);
    }

    private sealed class TextBoxState
    {
        public NumericInputMode Mode { get; set; }
        public EventHandler<TextInputEventArgs> TextInputHandler { get; set; } = (_, _) => { };
        public EventHandler<RoutedEventArgs> PasteHandler { get; set; } = (_, _) => { };
    }

    private sealed class NumericUpDownState
    {
        public NumericInputMode Mode { get; set; }
        public EventHandler<TemplateAppliedEventArgs> TemplateAppliedHandler { get; set; } = (_, _) => { };
        public EventHandler<RoutedEventArgs> LoadedHandler { get; set; } = (_, _) => { };
        public EventHandler<FocusChangedEventArgs> LostFocusHandler { get; set; } = (_, _) => { };
    }
}
