using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Crescent.UI.Controls;
using Crescent.UI.Controls.Toasts;
using Crescent.Versioning;

using Version = Crescent.Versioning.Version;

namespace Crescent.UI.Windows
{
    public class UpdateDialog : Window
    {
        public Version version;
        public bool isPostUpdate;

        public UpdateDialog(Version version, bool isPostUpdate)
        {
            this.version = version;
            this.isPostUpdate = isPostUpdate;
            Background = Brushes.Transparent;
            TransparencyLevelHint = new[]
            {
                WindowTransparencyLevel.Transparent
            };

            Title = isPostUpdate ? $"Updated to Crescent {version.version}" : $"Update Available ({version.version})";
            Width = 500;
            Height = 360;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            WindowDecorations = WindowDecorations.None;

            Content = GetLayout();
        }

        public Control GetLayout()
        {
            Grid rootGrid = new()
            {
                Margin = new Thickness(24)
            };

            rootGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            rootGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            rootGrid.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Star));
            rootGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

            TextBlock headerBlock = new()
            {
                Text = isPostUpdate ? $"Crescent {version.version}" : $"Crescent {version.version} is Available",
                FontSize = 20,
                FontWeight = FontWeight.Bold,
                Foreground = Brushes.White
            };
            Grid.SetRow(headerBlock, 0);

            string subtitleText = isPostUpdate ? $"Successfully updated from {VersionTracker.Instance.previousVersion} to {version.version}" : $"You are currently using {Runtime.Current.Version}";
            TextBlock subtitleBlock = new()
            {
                Text = subtitleText,
                FontSize = 13,
                Foreground = Colors.Accent,
                Margin = new Thickness(0, 4, 0, 14)
            };
            Grid.SetRow(subtitleBlock, 1);

            Border notesBorder = new()
            {
                Background = Colors.MainPanelEnd,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 0, 18),
                Child = new MiddleClickScrollViewer
                {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = ApplyMarkdown(version.releaseNotes)
                }
            };
            Grid.SetRow(notesBorder, 2);

            StackPanel buttonRow = new()
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 10
            };

            if (isPostUpdate)
            {
                CrescentButton closeButton = new(Colors.Accent)
                {
                    Content = "Ok",
                    Width = 120,
                    Height = 36
                };

                closeButton.onClick += async () =>
                {
                    await VersionTracker.Instance.AcknowledgePopupAsync();
                    Close();
                };

                buttonRow.Children.Add(closeButton);
            }
            else
            {
                CrescentButton laterButton = new(ButtonStyle.Translucent)
                {
                    Content = "Later",
                    Width = 100,
                    Height = 36
                };
                laterButton.onClick += () => Close();

                CrescentButton updateButton = new(Colors.Accent)
                {
                    Content = "Update & Restart",
                    Width = 150,
                    Height = 36
                };

                updateButton.onClick += async () =>
                {
                    updateButton.IsEnabled = false;
                    laterButton.IsEnabled = false;
                    Close();
                    await RunManagerUpdateWithToastsAsync(version);
                };

                buttonRow.Children.Add(laterButton);
                buttonRow.Children.Add(updateButton);
            }

            Grid.SetRow(buttonRow, 3);
            rootGrid.Children.Add(headerBlock);
            rootGrid.Children.Add(subtitleBlock);
            rootGrid.Children.Add(notesBorder);
            rootGrid.Children.Add(buttonRow);

            Border windowFrame = new()
            {
                Background = Colors.MainGradient,
                BorderBrush = Colors.Separator,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                ClipToBounds = true,
                Child = rootGrid
            };

            return windowFrame;
        }

        private static Control ApplyMarkdown(string markdown)
        {
            StackPanel root = new() {Spacing = 6};
            if (string.IsNullOrWhiteSpace(markdown))
            {
                root.Children.Add(new TextBlock
                {
                    Text = "No changelog provided for this release",
                    FontSize = 13,
                    Foreground = Brushes.LightGray
                });
                return root;
            }

            string[] lines = markdown.Replace("\r\n", "\n").Split('\n');
            bool lastWasSpacer = true;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd();
                if (string.IsNullOrWhiteSpace(line))
                {
                    if (!lastWasSpacer)
                    {
                        root.Children.Add(new Border {Height = 4});
                        lastWasSpacer = true;
                    }
                    continue;
                }

                lastWasSpacer = false;

                if (line.StartsWith("### "))
                {
                    root.Children.Add(new TextBlock
                    {
                        Text = line[4..].Trim(),
                        FontSize = 14,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = Brushes.White,
                        Margin = new Thickness(0, 6, 0, 0),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                else if (line.StartsWith("## "))
                {
                    root.Children.Add(new TextBlock
                    {
                        Text = line[3..].Trim(),
                        FontSize = 15,
                        FontWeight = FontWeight.Bold,
                        Foreground = Brushes.White,
                        Margin = new Thickness(0, 6, 0, 2),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                else if (line.StartsWith("# "))
                {
                    root.Children.Add(new TextBlock
                    {
                        Text = line[2..].Trim(),
                        FontSize = 17,
                        FontWeight = FontWeight.Bold,
                        Foreground = Brushes.White,
                        Margin = new Thickness(0, 6, 0, 2),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                else if (line.TrimStart().StartsWith("- ") || line.TrimStart().StartsWith("* "))
                {
                    string bulletText = line.TrimStart()[2..];
                    TextBlock textBlock = new()
                    {
                        FontSize = 13,
                        Foreground = Brushes.LightGray,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(8, 0, 0, 0)
                    };
                    textBlock.Inlines!.Add(new Run("• "));
                    AppendFormattedInlines(textBlock.Inlines, bulletText);
                    root.Children.Add(textBlock);
                }
                else
                {
                    TextBlock textBlock = new()
                    {
                        FontSize = 13,
                        Foreground = Brushes.LightGray,
                        TextWrapping = TextWrapping.Wrap
                    };
                    AppendFormattedInlines(textBlock.Inlines!, line);
                    root.Children.Add(textBlock);
                }
            }

            return root;
        }

        private static void AppendFormattedInlines(InlineCollection inlines, string text)
        {
            MatchCollection matches = Regex.Matches(text, @"(\*\*[^*]+\*\*|`[^`]+`|\*[^*]+\*)");
            int lastIndex = 0;

            foreach (Match match in matches)
            {
                if (match.Index > lastIndex) inlines.Add(new Run(text[lastIndex..match.Index]));
                string token = match.Value;
                
                if (token.StartsWith("**")) inlines.Add(new Run(token[2..^2])
                {
                    FontWeight = FontWeight.Bold, 
                    Foreground = Brushes.White
                });
                else if (token.StartsWith("`"))
                    inlines.Add(new Run(token[1..^1])
                    {
                        FontFamily = new FontFamily("Consolas")
                    });
                else if (token.StartsWith("*"))
                    inlines.Add(new Run(token[1..^1])
                    {
                        FontStyle = FontStyle.Italic
                    });

                lastIndex = match.Index + match.Length;
            }

            if (lastIndex < text.Length)
                inlines.Add(new Run(text[lastIndex..]));
        }

        public static async Task RunManagerUpdateWithToastsAsync(Version release)
        {
            ToastManager.ShowProgress("Updating Crescent", $"Downloading {release.version}...", release.assetName, 0, false);
            bool success = await GithubUpdater.UpdateAsync(release, (downloadedBytes, totalBytes) =>
            {
                double percentage = totalBytes > 0 ? (double)downloadedBytes / totalBytes * 100.0 : 0;
                double downloadedMegabytes = downloadedBytes / 1048576.0;
                double totalMegabytes = totalBytes / 1048576.0;
                string progressStatus = totalBytes > 0 ? $"Downloading {release.version} ({downloadedMegabytes:F1} MB / {totalMegabytes:F1} MB)" : $"Downloading {release.version} ({downloadedMegabytes:F1} MB)";

                ToastManager.ShowProgress("Updating Crescent", progressStatus, release.assetName, percentage, totalBytes <= 0);
            }, stageMessage => ToastManager.ShowProgress("Updating Crescent", stageMessage, release.version, 100, true));

            if (!success) ToastManager.CompleteProgress("Update Failed", $"Could not install Crescent {release.version} :(", ToastType.Error, 4000);
        }
    }
}