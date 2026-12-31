using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using MusicPlayer.Helpers;
using MusicPlayer.Services;

namespace MusicPlayer.Controls;

/// <summary>Kontrol Playing Next di tiga jendela pemutar.</summary>
public sealed partial class QueueModeButtons : UserControl
{
    private bool _saving;

    public QueueModeButtons()
    {
        InitializeComponent();
        Animations.AttachVisibilityFade(UndoButton);
        Animations.AttachButtonFeedback(UndoButton, SaveQueueButton);
    }

    public PlaybackService Playback { get; } = App.Playback;

    private void Undo_Click(object sender, RoutedEventArgs e) => Playback.UndoQueue();

    private bool CanSave(int count) => count > 0;

    private async void SaveQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_saving)
            return;
        _saving = true;
        try
        {
            if (!await QueuePlaylistDialog.SaveAsync(this, PlaylistFiles.ExportAsync) || !IsLoaded)
                return;
            SaveIcon.Symbol = Symbol.Accept;
            AutomationProperties.SetName(SaveQueueButton, "Queue saved");
            ToolTipService.SetToolTip(SaveQueueButton, "Queue saved");
            await Task.Delay(1800);
            SaveIcon.Symbol = Symbol.Save;
            AutomationProperties.SetName(SaveQueueButton, "Save Queue as Playlist");
            ToolTipService.SetToolTip(SaveQueueButton, "Save Queue as Playlist…");
        }
        finally
        {
            _saving = false;
        }
    }

    private void Shuffle_Click(object sender, RoutedEventArgs e) => Playback.IsShuffle = ShuffleToggle.IsChecked == true;

    private void Repeat_Click(object sender, RoutedEventArgs e)
    {
        Playback.CycleRepeat();
        // Tiga keadaan (Off, All, One): dari All ke One tombol tetap menyala
        RepeatToggle.IsChecked = Playback.IsRepeatOn;
    }

    private void Autoplay_Click(object sender, RoutedEventArgs e) => Playback.AutoplayEnabled = AutoplayToggle.IsChecked == true;
}
