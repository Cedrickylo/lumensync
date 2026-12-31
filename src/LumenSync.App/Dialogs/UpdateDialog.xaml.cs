using System.Diagnostics;
using System.Text.RegularExpressions;
using LumenSync.App.Services;
using LumenSync.Core.Engine;
using LumenSync.Core.Models;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace LumenSync.App.Dialogs;

public sealed partial class UpdateDialog : UserControl
{
    private readonly AvailableUpdateInfo _update;
    private CancellationTokenSource? _downloadCts;
    private bool _isDownloading;
    private bool _allowCloseAfterInstall;

    public bool IsDownloadInProgress => _isDownloading && !_allowCloseAfterInstall;
    public event Action? RequestClose;

    public UpdateDialog(AvailableUpdateInfo update)
    {
        InitializeComponent();
        _update = update;

        PopulateHeader();
        PopulateNativeMarkdownNotes(update.ReleaseNotesMarkdown);

        if (!update.HasDownloadableAsset)
        {
            PrimaryActionBtn.IsEnabled = false;
            DialogInfoBar.Severity = InfoBarSeverity.Informational;
            DialogInfoBar.Message = "No Windows x64 installer asset was attached to this release. Use 'View on GitHub' to download manually.";
            DialogInfoBar.IsOpen = true;
        }
    }

    public void CleanupOnClosed()
    {
        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        _downloadCts = null;
    }

    private void PopulateHeader()
    {
        ReleaseTitleText.Text = string.IsNullOrWhiteSpace(_update.Title)
            ? $"LumenSync v{_update.Version}"
            : _update.Title;

        VersionTransitionText.Text = $"v{AppVersionInfo.CurrentVersion} → v{_update.Version}";

        var installKind = AppUpdateInstaller.DetectInstallKind();
        bool usePortable = installKind == LumenSyncInstallKind.PortableWritable && !string.IsNullOrWhiteSpace(_update.PortableAssetUrl);
        long sizeBytes = usePortable ? _update.PortableSizeBytes : (_update.InstallerSizeBytes > 0 ? _update.InstallerSizeBytes : _update.PortableSizeBytes);

        var metaParts = new List<string>();
        if (_update.PublishedAtUtc.HasValue)
        {
            metaParts.Add($"Released {_update.PublishedAtUtc.Value.LocalDateTime:MMM d, yyyy}");
        }
        if (sizeBytes > 0)
        {
            metaParts.Add(FormatBytes(sizeBytes));
        }
        metaParts.Add(usePortable ? "Portable auto-update" : (installKind == LumenSyncInstallKind.InnoSetupInstalled ? "Silent auto-update" : "Installer download"));
        ReleaseMetaText.Text = string.Join(" · ", metaParts);

        InstallHintText.Text = installKind switch
        {
            LumenSyncInstallKind.InnoSetupInstalled => "Verified with SHA-256 · Updates automatically and relaunches.",
            LumenSyncInstallKind.PortableWritable => "Verified with SHA-256 · Replaces portable files and relaunches.",
            _ => "Verified with SHA-256 · Launches setup wizard after download."
        };
    }

    private void PopulateNativeMarkdownNotes(string? markdown)
    {
        ReleaseNotesContainer.Children.Clear();
        string cleaned = GitHubUpdateService.CleanReleaseNotesForDisplay(markdown);
        string[] lines = cleaned.Replace("\r\n", "\n").Split('\n');

        bool firstBlock = true;
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line)) continue;

            if (line == "---" || line == "***")
            {
                ReleaseNotesContainer.Children.Add(new Border
                {
                    Height = 1,
                    Margin = new Thickness(0, 4, 0, 4),
                    Background = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"]
                });
                firstBlock = false;
                continue;
            }

            // Headings (##, ###, ####)
            if (line.StartsWith('#'))
            {
                int level = 0;
                while (level < line.Length && line[level] == '#') level++;
                string headingText = line[level..].Trim();
                if (!string.IsNullOrEmpty(headingText))
                {
                    ReleaseNotesContainer.Children.Add(new TextBlock
                    {
                        Text = headingText,
                        FontSize = level <= 2 ? 15 : 13.5,
                        FontWeight = FontWeights.SemiBold,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, firstBlock ? 0 : 6, 0, 1)
                    });
                    firstBlock = false;
                }
                continue;
            }

            // Bullet list items (- or *)
            if ((line.StartsWith("- ") || line.StartsWith("* ")) && line.Length > 2)
            {
                string itemText = line[2..].Trim();
                var grid = new Grid { ColumnSpacing = 8, Margin = new Thickness(4, 0, 0, 0) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var bullet = new TextBlock
                {
                    Text = "•",
                    FontSize = 13,
                    Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                };
                Grid.SetColumn(bullet, 0);

                var rtb = BuildInlineRichTextBlock(itemText);
                Grid.SetColumn(rtb, 1);

                grid.Children.Add(bullet);
                grid.Children.Add(rtb);
                ReleaseNotesContainer.Children.Add(grid);
                firstBlock = false;
                continue;
            }

            ReleaseNotesContainer.Children.Add(BuildInlineRichTextBlock(line));
            firstBlock = false;
        }
    }

    private static RichTextBlock BuildInlineRichTextBlock(string text)
    {
        var rtb = new RichTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            IsTextSelectionEnabled = true
        };
        var para = new Paragraph();

        // Tokenize **bold**, `inline code`, and [label](https://url)
        int pos = 0;
        foreach (Match m in InlineMarkdownRegex().Matches(text))
        {
            if (m.Index > pos)
            {
                para.Inlines.Add(new Run { Text = text[pos..m.Index] });
            }

            if (m.Groups["bold"].Success)
            {
                para.Inlines.Add(new Run { Text = m.Groups["bold"].Value, FontWeight = FontWeights.SemiBold });
            }
            else if (m.Groups["code"].Success)
            {
                para.Inlines.Add(new Run
                {
                    Text = m.Groups["code"].Value,
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 12
                });
            }
            else if (m.Groups["linkText"].Success && m.Groups["linkUrl"].Success)
            {
                string url = m.Groups["linkUrl"].Value;
                if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
                    && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                {
                    var hl = new Hyperlink { NavigateUri = uri };
                    hl.Inlines.Add(new Run { Text = m.Groups["linkText"].Value });
                    para.Inlines.Add(hl);
                }
                else
                {
                    para.Inlines.Add(new Run { Text = m.Groups["linkText"].Value });
                }
            }

            pos = m.Index + m.Length;
        }

        if (pos < text.Length)
        {
            para.Inlines.Add(new Run { Text = text[pos..] });
        }

        rtb.Blocks.Add(para);
        return rtb;
    }

    private async void OnPrimaryActionClick(object sender, RoutedEventArgs e)
    {
        if (_isDownloading)
        {
            _downloadCts?.Cancel();
            return;
        }

        _isDownloading = true;
        DialogInfoBar.IsOpen = false;
        ProgressPanel.Visibility = Visibility.Visible;
        DownloadProgressBar.IsIndeterminate = true;
        DownloadProgressBar.Value = 0;
        ProgressStatusText.Text = "Connecting to GitHub Releases...";
        ProgressPercentText.Text = string.Empty;

        PrimaryActionBtn.Content = "Cancel download";
        SkipVersionBtn.IsEnabled = false;
        LaterBtn.Visibility = Visibility.Collapsed;
        DismissHeaderBtn.IsEnabled = false;

        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();
        CancellationToken ct = _downloadCts.Token;

        var progress = new Progress<UpdateDownloadProgress>(p =>
        {
            DispatcherQueue.TryEnqueue(() => UpdateProgressUi(p));
        });

        try
        {
            await AppUpdateInstaller.DownloadAndApplyUpdateAsync(_update, progress, ct);
            _allowCloseAfterInstall = true;
            RequestClose?.Invoke();
        }
        catch (OperationCanceledException)
        {
            ResetAfterFailedOrCancelled("Download cancelled.", InfoBarSeverity.Informational);
        }
        catch (Exception ex)
        {
            ResetAfterFailedOrCancelled(ex.Message, InfoBarSeverity.Error);
        }
    }

    private void UpdateProgressUi(UpdateDownloadProgress p)
    {
        switch (p.Stage)
        {
            case UpdateDownloadStage.Downloading:
                if (p.Percent.HasValue)
                {
                    DownloadProgressBar.IsIndeterminate = false;
                    DownloadProgressBar.Value = p.Percent.Value;
                    ProgressPercentText.Text = $"{p.Percent.Value:0}%";
                    string speed = p.BytesPerSecond > 0 ? $" · {FormatBytes((long)p.BytesPerSecond)}/s" : "";
                    ProgressStatusText.Text = $"Downloading {FormatBytes(p.BytesReceived)} / {FormatBytes(p.TotalBytes!.Value)}{speed}";
                }
                else
                {
                    DownloadProgressBar.IsIndeterminate = true;
                    ProgressPercentText.Text = string.Empty;
                    ProgressStatusText.Text = $"Downloading {FormatBytes(p.BytesReceived)}...";
                }
                break;

            case UpdateDownloadStage.VerifyingChecksum:
                DownloadProgressBar.IsIndeterminate = true;
                ProgressPercentText.Text = string.Empty;
                ProgressStatusText.Text = "Verifying SHA-256 integrity checksum...";
                break;

            case UpdateDownloadStage.PreparingInstaller:
                DownloadProgressBar.IsIndeterminate = true;
                ProgressPercentText.Text = "100%";
                ProgressStatusText.Text = "Installing update and restarting LumenSync...";
                PrimaryActionBtn.IsEnabled = false;
                break;
        }
    }

    private void ResetAfterFailedOrCancelled(string message, InfoBarSeverity severity)
    {
        _isDownloading = false;
        ProgressPanel.Visibility = Visibility.Collapsed;
        PrimaryActionBtn.Content = "Retry download";
        PrimaryActionBtn.IsEnabled = true;
        SkipVersionBtn.IsEnabled = true;
        LaterBtn.Visibility = Visibility.Visible;
        DismissHeaderBtn.IsEnabled = true;
        DialogInfoBar.Severity = severity;
        DialogInfoBar.Message = message;
        DialogInfoBar.IsOpen = true;
    }

    private void OnSkipVersionClick(object sender, RoutedEventArgs e)
    {
        if (_isDownloading) return;
        AppController.Current.Engine.SkipUpdateVersion(_update.Version);
        RequestClose?.Invoke();
    }

    private void OnLaterClick(object sender, RoutedEventArgs e)
    {
        if (_isDownloading) return;
        RequestClose?.Invoke();
    }

    private void OnViewOnGitHubClick(object sender, RoutedEventArgs e)
    {
        string url = GitHubUpdateService.IsTrustedGitHubUrl(_update.HtmlUrl)
            ? _update.HtmlUrl
            : AppVersionInfo.ReleasesPageUrl;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):0.0} MB";
        if (bytes >= 1024) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes} B";
    }

    [GeneratedRegex(@"\*\*(?<bold>[^*]+)\*\*|`(?<code>[^`]+)`|\[(?<linkText>[^\]]+)\]\((?<linkUrl>https?://[^\s)]+)\)")]
    private static partial Regex InlineMarkdownRegex();
}
