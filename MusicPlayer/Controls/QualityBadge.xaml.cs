using System;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MusicPlayer.Helpers;
using MusicPlayer.Library;
using MusicPlayer.Services;

namespace MusicPlayer.Controls;

/// <summary>Badge kualitas beserta popup-nya, sama di jendela utama, MiniPlayer, dan layar penuh.</summary>
public sealed partial class QualityBadge : UserControl
{
    // Penanda permintaan milik popup ini. Hasil lama tetap masuk cache, tetapi tidak mengubah UI lagu baru.
    private int _request;
    private Track? _checkingTrack;

    public QualityBadge()
    {
        InitializeComponent();
        Animations.AttachVisibilityFade(SourcePanel, SourceProgress);
        // Jangan membaca database dari setiap badge ketika lagu berganti dan popup tertutup.
        QualityFlyout.Opening += (_, _) => ShowSourceState();
        Loaded += (_, _) => Playback.PropertyChanged += Playback_PropertyChanged;
        Unloaded += (_, _) => Playback.PropertyChanged -= Playback_PropertyChanged;
    }

    public PlaybackService Playback { get; } = App.Playback;

    /// <summary>Di layar penuh, tampilkan nama codec untuk sumber lossy.</summary>
    public bool ShowCodec { get; set; }

    private string LabelFor(string category, string codec) => ShowCodec ? codec : category;

    /// <summary>Di LCD sempit, nama kualitas tetap tersedia lewat tooltip dan Narrator.</summary>
    public void SetIconOnly(bool iconOnly) =>
        BadgeLabel.Visibility = iconOnly ? Visibility.Collapsed : Visibility.Visible;

    private void AudioSettings_Click(object sender, RoutedEventArgs e)
    {
        QualityFlyout.Hide();
        App.MainWindow.OpenAudioSettings();
    }

    private void Playback_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PlaybackService.CurrentTrack) || !QualityFlyout.IsOpen)
            return;

        if (Playback.CurrentTrack is null)
        {
            QualityFlyout.Hide();
            return;
        }

        ShowSourceState();
        if (Animations.Enabled)
            Animations.FadeIn(SourceHeader, 200);
    }

    /// <summary>Hasil yang sudah pernah diperiksa untuk lagu ini, atau tombol untuk memeriksanya.</summary>
    private void ShowSourceState()
    {
        var track = Playback.CurrentTrack;
        bool checking = track is not null && ReferenceEquals(track, _checkingTrack);
        SetChecking(checking);
        // Bitrate rata-rata file dari library, bukan bitrate sesaat saat playback.
        bool showBitrate = track is { BitrateKbps: > 0 }
            && string.Equals(track.Codec, "FLAC", StringComparison.OrdinalIgnoreCase);
        FileBitrateText.Text = showBitrate ? $"{track!.BitrateKbps:N0} kbps average" : "";
        FileBitrateText.Visibility = showBitrate ? Visibility.Visible : Visibility.Collapsed;
        if (track is not null && App.QualityChecks.Cached(track) is { } report)
        {
            ShowReport(track, report);
            return;
        }

        SourcePanel.Visibility = Visibility.Collapsed;
        CheckSourceButton.Visibility = track is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetChecking(bool checking)
    {
        CheckSourceButton.IsEnabled = !checking;
        SourceProgress.IsActive = checking;
        SourceProgress.Visibility = checking ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void CheckSource_Click(object sender, RoutedEventArgs e)
    {
        if (Playback.CurrentTrack is not { } track)
            return;

        int request = ++_request;
        _checkingTrack = track;
        SourcePanel.Visibility = Visibility.Collapsed;
        SetChecking(true);

        bool IsCurrent() => request == _request && QualityFlyout.IsOpen &&
            ReferenceEquals(Playback.CurrentTrack, track);

        try
        {
            var report = await App.QualityChecks.AnalyzeAsync(track);
            if (IsCurrent())
                ShowReport(track, report);
        }
        catch (Exception ex)
        {
            if (!IsCurrent())
                return;

            Spectrum.Visibility = Visibility.Collapsed;
            SourceVerdictText.Text = "Couldn't analyze this song";
            SourceDetailText.Text = ex.Message;
            SourcePanel.Visibility = Visibility.Visible;
        }
        finally
        {
            if (request == _request)
            {
                _checkingTrack = null;
                if (IsCurrent())
                    SetChecking(false);
            }
        }
    }

    private void ShowReport(Track track, QualityReport report)
    {
        CheckSourceButton.Visibility = Visibility.Collapsed;
        SourcePanel.Visibility = Visibility.Visible;
        SourceVerdictText.Text = Formatters.SourceVerdictText(report, track);
        SourceDetailText.Text = Formatters.SourceDetailText(report, track);
        Spectrum.Visibility = Visibility.Visible;
        Spectrum.Show(report);
    }
}
