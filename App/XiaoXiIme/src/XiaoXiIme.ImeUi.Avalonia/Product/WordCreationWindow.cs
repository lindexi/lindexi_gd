using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using XiaoXiIme.Dictionary;
using XiaoXiIme.ImeHost;

namespace XiaoXiIme.ImeUi.Avalonia;

/// <summary>Edits a personal word without committing it to the originating application.</summary>
public sealed partial class WordCreationWindow : Window
{
    /// <summary>Provides the current dictionary and durable word registration.</summary>
    public required ImeHostService Host { private get; init; }
    private CancellationTokenSource? _lookup;
    private bool _saving;
    private bool _unknown;

    /// <summary>Creates the editor for the active input host.</summary>
    public WordCreationWindow()
    {
        var previous = OperatingSystem.IsWindows() ? GetForegroundWindow() : 0;
        InitializeComponent();
        Opened += (_, _) => Word.Focus();
        Closed += (_, _) => _lookup?.Cancel();
        Closing += (_, args) =>
        {
            if (args.CloseReason != WindowCloseReason.WindowClosing) return;
            args.Cancel = _saving;
            if (!_saving && IsActive && previous != 0 && OperatingSystem.IsWindows()) SetForegroundWindow(previous);
        };
        Word.TextChanging += SuggestAsync;
        Reading.TextChanging += (_, _) =>
        {
            _lookup?.Cancel();
            UpdateForm();
        };
        UpdateForm();
    }

    private void DragTitleBar(object? sender, PointerPressedEventArgs args)
    {
        if (args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(args);
    }

    private void Cancel(object? sender, RoutedEventArgs args) => Close();

    private string WordText => Word.Text?.Trim() ?? string.Empty;
    private string Pronunciation => string.Join(' ', (Reading.Text ?? string.Empty).ToLowerInvariant().Replace('ü', 'v')
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static bool InvalidWord(string text) =>
        text.Length > PhoneticDictionarySourceParser.MaxTextLength || text.Any(char.IsControl);

    private void UpdateForm(bool failed = false)
    {
        var labels = LocalizedText.Current.WordCreation;
        var text = WordText;
        var reading = Pronunciation;
        var invalidWord = InvalidWord(text);
        var validReading = PhoneticDictionarySourceParser.IsPinyinReading(reading);
        Save.IsEnabled = text.Length > 0 && !invalidWord && validReading;
        Reading.Watermark = _unknown ? labels.ManualHint : labels.ReadingHint;
        string? warning = invalidWord ? labels.InvalidWord :
            reading.Length > 0 && !validReading ? labels.Invalid :
            _unknown && reading.Length == 0 ? labels.Unknown : null;
        ErrorIcon.IsVisible = failed;
        WarningIcon.IsVisible = !failed && warning is not null;
        InfoIcon.IsVisible = !failed && warning is null;
        Message.Text = failed ? labels.Failed : warning ?? (text.Length == 0 ? labels.Hint : labels.EditHint);
    }

    private async void SuggestAsync(object? sender, TextChangingEventArgs args)
    {
        _lookup?.Cancel();
        _unknown = false;
        Reading.Text = string.Empty;
        UpdateForm();
        var text = WordText;
        if (text.Length == 0 || InvalidWord(text)) return;

        using var lookup = new CancellationTokenSource();
        _lookup = lookup;
        try
        {
            await Task.Delay(150, lookup.Token);
            var suggestion = await Host.SuggestWordReadingAsync(text, lookup.Token);
            if (lookup.IsCancellationRequested) return;
            _lookup = null;
            if (PhoneticDictionarySourceParser.IsPinyinReading(suggestion))
            {
                Reading.Text = suggestion;
            }
            else
            {
                _unknown = true;
                UpdateForm();
                if (Word.IsFocused) Reading.Focus();
            }
        }
        catch (OperationCanceledException) when (lookup.IsCancellationRequested)
        {
            // A newer word or a manual reading takes precedence.
        }
        finally
        {
            if (_lookup == lookup) _lookup = null;
        }
    }

    private async void SaveAsync(object? sender, RoutedEventArgs args)
    {
        if (_saving || !Save.IsEnabled) return;
        _saving = true;
        IsEnabled = false;
        bool saved;
        try
        {
            saved = await Host.SaveWordAsync(WordText, Pronunciation);
        }
        catch (OperationCanceledException)
        {
            saved = false;
        }
        finally
        {
            _saving = false;
            IsEnabled = true;
        }
        if (saved) Close();
        else
        {
            UpdateForm(failed: true);
            Reading.Focus();
        }
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
}
