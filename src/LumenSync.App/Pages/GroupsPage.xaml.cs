using LumenSync.App.Services;
using LumenSync.Core.Models;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace LumenSync.App.Pages;

public sealed partial class GroupsPage : Page
{
    private bool _suppress = true;
    private bool _isCompact;

    public GroupsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppController.Current.Engine.StateChanged += OnEngineStateChanged;
        ApplyResponsiveLayout();
        RebuildPage();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppController.Current.Engine.StateChanged -= OnEngineStateChanged;
    }

    private void OnEngineStateChanged() => DispatcherQueue.TryEnqueue(RebuildPage);

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 740;
        if (compact != _isCompact)
        {
            _isCompact = compact;
            ApplyResponsiveLayout();
            RebuildPage();
        }
    }

    private void ApplyResponsiveLayout()
    {
        if (_isCompact)
        {
            HeaderActionCol.Width = new GridLength(0);
            Grid.SetRow(HeaderActionsPanel, 1);
            Grid.SetColumn(HeaderActionsPanel, 0);
            HeaderActionsPanel.HorizontalAlignment = HorizontalAlignment.Left;
        }
        else
        {
            HeaderActionCol.Width = GridLength.Auto;
            Grid.SetRow(HeaderActionsPanel, 0);
            Grid.SetColumn(HeaderActionsPanel, 1);
            HeaderActionsPanel.HorizontalAlignment = HorizontalAlignment.Right;
        }
    }

    private void RebuildPage()
    {
        _suppress = true;
        try
        {
            var engine = AppController.Current.Engine;
            var settings = AppController.Current.Settings;
            var snaps = engine.GetDeviceSnapshots();

            if (settings.SyncGroups.Count == 0)
            {
                engine.EnsureDefaultSyncGroup();
            }

            GroupsListPanel.Children.Clear();
            foreach (var grp in settings.SyncGroups)
            {
                GroupsListPanel.Children.Add(BuildGroupCard(grp, snaps, settings.SyncGroups.Count > 1));
            }

            var unlinked = snaps.Where(s => string.IsNullOrEmpty(s.SyncGroupId)).ToList();
            UnlinkedCountNum.Text = unlinked.Count.ToString();
            UnlinkedDevicesPanel.Children.Clear();

            if (unlinked.Count == 0)
            {
                UnlinkedDevicesPanel.Children.Add(new TextBlock
                {
                    Text = snaps.Count == 0
                        ? "No lights configured yet. Add lights in Device setup."
                        : "All configured lights are linked to a Sync Group.",
                    Style = (Style)Application.Current.Resources["MutedCaptionStyle"],
                    TextWrapping = TextWrapping.Wrap
                });
            }
            else
            {
                foreach (var snap in unlinked)
                {
                    UnlinkedDevicesPanel.Children.Add(BuildUnlinkedDeviceRow(snap, settings.SyncGroups));
                }
            }
        }
        finally
        {
            _suppress = false;
        }
    }

    private Border BuildGroupCard(SyncGroupConfig grp, List<LightDeviceSnapshot> allSnaps, bool canDelete)
    {
        var linked = allSnaps.Where(s => s.SyncGroupId == grp.Id).ToList();
        var card = new Border { Style = (Style)Application.Current.Resources["SurfaceCardStyle"] };
        var stack = new StackPanel { Spacing = 12 };

        // Group header row
        var header = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        nameRow.Children.Add(new FontIcon { Glyph = "\uE71B", FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        nameRow.Children.Add(new TextBlock
        {
            Text = grp.Name,
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        titleStack.Children.Add(nameRow);

        var countRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        countRow.Children.Add(new TextBlock
        {
            Text = linked.Count.ToString(),
            MinWidth = 14,
            Style = (Style)Application.Current.Resources["MutedTabularNumberStyle"],
            TextAlignment = TextAlignment.Left
        });
        countRow.Children.Add(new TextBlock
        {
            Text = linked.Count == 1 ? "linked light · Mode:" : "linked lights · Mode:",
            Style = (Style)Application.Current.Resources["MutedCaptionStyle"]
        });
        countRow.Children.Add(new TextBlock
        {
            Text = grp.Mode.ToString(),
            Style = (Style)Application.Current.Resources["MutedCaptionStyle"]
        });
        titleStack.Children.Add(countRow);

        var headerControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };

        var modeCombo = new ComboBox { MinWidth = 128 };
        LightingMode[] groupModes =
        {
            LightingMode.Color, LightingMode.Screen, LightingMode.Music, LightingMode.Blend,
            LightingMode.Effects, LightingMode.Gradient, LightingMode.DualZone, LightingMode.ReadingLight,
            LightingMode.Nightlight, LightingMode.Circadian, LightingMode.PcLoad, LightingMode.Studio
        };
        foreach (var m in groupModes)
        {
            modeCombo.Items.Add(new ComboBoxItem { Content = m.ToString(), Tag = m });
        }
        foreach (ComboBoxItem ci in modeCombo.Items)
        {
            if (ci.Tag is LightingMode lm && lm == grp.Mode) { modeCombo.SelectedItem = ci; break; }
        }
        modeCombo.SelectionChanged += (_, _) =>
        {
            if (_suppress) return;
            if ((modeCombo.SelectedItem as ComboBoxItem)?.Tag is LightingMode lm)
            {
                grp.Mode = lm;
                grp.PowerOn = true;
                AppController.Current.Engine.NotifySettingsMutated();
            }
        };

        var powerToggle = new ToggleSwitch
        {
            IsOn = grp.PowerOn,
            MinWidth = 0,
            OnContent = "",
            OffContent = "",
            VerticalAlignment = VerticalAlignment.Center
        };
        powerToggle.Toggled += (_, _) =>
        {
            if (_suppress) return;
            grp.PowerOn = powerToggle.IsOn;
            foreach (var d in AppController.Current.Settings.Devices.Where(x => x.SyncGroupId == grp.Id))
                d.PowerOn = powerToggle.IsOn;
            AppController.Current.Engine.NotifySettingsMutated();
        };

        headerControls.Children.Add(modeCombo);
        headerControls.Children.Add(powerToggle);

        if (canDelete)
        {
            var delBtn = new Button { Content = "Delete" };
            delBtn.Click += (_, _) => AppController.Current.Engine.DeleteSyncGroup(grp.Id);
            headerControls.Children.Add(delBtn);
        }

        if (_isCompact)
        {
            header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(titleStack, 0); Grid.SetColumn(titleStack, 0); Grid.SetColumnSpan(titleStack, 2);
            Grid.SetRow(headerControls, 1); Grid.SetColumn(headerControls, 0); Grid.SetColumnSpan(headerControls, 2);
        }
        else
        {
            Grid.SetColumn(titleStack, 0);
            Grid.SetColumn(headerControls, 1);
        }
        header.Children.Add(titleStack);
        header.Children.Add(headerControls);
        stack.Children.Add(header);

        // Master brightness row with fixed-width non-jittering readout
        var brightRow = new Grid { ColumnSpacing = 10 };
        brightRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(116) });
        brightRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        brightRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });

        var brightLabel = new TextBlock
        {
            Text = "Group brightness",
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["MutedCaptionStyle"]
        };
        var brightPct = new TextBlock
        {
            Text = $"{grp.MasterBrightness}%",
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["MutedTabularNumberStyle"]
        };
        var brightSlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = grp.MasterBrightness,
            VerticalAlignment = VerticalAlignment.Center
        };
        brightSlider.ValueChanged += (_, e) =>
        {
            brightPct.Text = $"{(int)e.NewValue}%";
            if (_suppress) return;
            grp.MasterBrightness = (int)e.NewValue;
            AppController.Current.Engine.NotifyManualBrightnessEdit();
            AppController.Current.Engine.NotifySettingsMutated(debounceSave: true);
        };
        Grid.SetColumn(brightLabel, 0);
        Grid.SetColumn(brightSlider, 1);
        Grid.SetColumn(brightPct, 2);
        brightRow.Children.Add(brightLabel);
        brightRow.Children.Add(brightSlider);
        brightRow.Children.Add(brightPct);
        stack.Children.Add(brightRow);

        // Linked devices section
        if (linked.Count == 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "No lights are linked in this group yet. Link any light below to synchronize them together.",
                Style = (Style)Application.Current.Resources["MutedCaptionStyle"],
                TextWrapping = TextWrapping.Wrap
            });
        }
        else
        {
            stack.Children.Add(new TextBlock
            {
                Text = "Manual sync offset compensates for wireless latency (e.g., set Bluetooth to -60 ms or USB to +60 ms so both strips react together).",
                Style = (Style)Application.Current.Resources["MutedCaptionStyle"],
                TextWrapping = TextWrapping.Wrap
            });

            var membersPanel = new StackPanel { Spacing = 8 };
            foreach (var snap in linked)
            {
                membersPanel.Children.Add(BuildLinkedMemberRow(snap));
            }
            stack.Children.Add(membersPanel);
        }

        card.Child = stack;
        return card;
    }

    private Border BuildLinkedMemberRow(LightDeviceSnapshot snap)
    {
        var rowCard = new Border { Style = (Style)Application.Current.Resources["SubtleSurfaceCardStyle"] };
        var container = new StackPanel { Spacing = 8 };

        // Top info & actions
        var top = new Grid { ColumnSpacing = 10, RowSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleLine.Children.Add(new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = new SolidColorBrush(snap.Status == ConnectionStatus.Connected
                ? ColorHelper.FromArgb(255, 34, 197, 94)
                : ColorHelper.FromArgb(255, 130, 140, 155))
        });
        titleLine.Children.Add(new TextBlock
        {
            Text = snap.Name,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        info.Children.Add(titleLine);

        string spec = snap.Transport == DeviceTransport.RobobloqUsb
            ? $"USB · {snap.LedCount} LEDs · {(int)snap.Sides} sides"
            : "Bluetooth LE · ELK-BLEDOM";
        info.Children.Add(new TextBlock
        {
            Text = $"{spec} · {snap.Status}",
            Style = (Style)Application.Current.Resources["MutedCaptionStyle"]
        });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var openBtn = new Button { Content = "Controls" };
        openBtn.Click += (_, _) => AppController.Current.NavigateToDeviceControl(snap.Id);

        var unlinkBtn = new Button { Content = "Unlink" };
        unlinkBtn.Click += (_, _) => AppController.Current.Engine.SetDeviceSyncGroup(snap.Id, null);

        actions.Children.Add(openBtn);
        actions.Children.Add(unlinkBtn);

        Grid.SetColumn(info, 0);
        Grid.SetColumn(actions, 1);
        top.Children.Add(info);
        top.Children.Add(actions);
        container.Children.Add(top);

        // Sync offset control row with fixed-width non-jittering ms readout
        var offsetGrid = new Grid { ColumnSpacing = 8 };
        offsetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        offsetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        offsetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        offsetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        offsetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
        offsetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var offsetLbl = new TextBlock
        {
            Text = "Sync offset",
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["MutedCaptionStyle"]
        };

        var offsetVal = new TextBlock
        {
            Text = FormatOffsetMs(snap.GroupSyncOffsetMs),
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["MutedTabularNumberStyle"]
        };

        var offsetSlider = new Slider
        {
            Minimum = -500,
            Maximum = 500,
            StepFrequency = 5,
            Value = snap.GroupSyncOffsetMs,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(offsetSlider, "Shift timing from -500 ms (earlier) to +500 ms (later)");

        offsetSlider.ValueChanged += (_, e) =>
        {
            int val = (int)Math.Round(e.NewValue);
            offsetVal.Text = FormatOffsetMs(val);
            if (_suppress) return;
            AppController.Current.Engine.SetDeviceGroupSyncOffset(snap.Id, val, debounceSave: true);
        };

        var minusBtn = new Button { Content = "−10", Padding = new Thickness(7, 3, 7, 3), FontSize = 11.5 };
        minusBtn.Click += (_, _) =>
        {
            int next = Math.Clamp((int)Math.Round(offsetSlider.Value) - 10, -500, 500);
            offsetSlider.Value = next;
        };

        var plusBtn = new Button { Content = "+10", Padding = new Thickness(7, 3, 7, 3), FontSize = 11.5 };
        plusBtn.Click += (_, _) =>
        {
            int next = Math.Clamp((int)Math.Round(offsetSlider.Value) + 10, -500, 500);
            offsetSlider.Value = next;
        };

        var resetBtn = new Button { Content = "Reset", Padding = new Thickness(8, 3, 8, 3), FontSize = 11.5 };
        resetBtn.Click += (_, _) => offsetSlider.Value = 0;

        Grid.SetColumn(offsetLbl, 0);
        Grid.SetColumn(minusBtn, 1);
        Grid.SetColumn(offsetSlider, 2);
        Grid.SetColumn(plusBtn, 3);
        Grid.SetColumn(offsetVal, 4);
        Grid.SetColumn(resetBtn, 5);

        offsetGrid.Children.Add(offsetLbl);
        offsetGrid.Children.Add(minusBtn);
        offsetGrid.Children.Add(offsetSlider);
        offsetGrid.Children.Add(plusBtn);
        offsetGrid.Children.Add(offsetVal);
        offsetGrid.Children.Add(resetBtn);
        container.Children.Add(offsetGrid);

        rowCard.Child = container;
        return rowCard;
    }

    private Border BuildUnlinkedDeviceRow(LightDeviceSnapshot snap, List<SyncGroupConfig> groups)
    {
        var rowCard = new Border { Style = (Style)Application.Current.Resources["SubtleSurfaceCardStyle"] };
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleLine.Children.Add(new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = new SolidColorBrush(snap.Status == ConnectionStatus.Connected
                ? ColorHelper.FromArgb(255, 34, 197, 94)
                : ColorHelper.FromArgb(255, 130, 140, 155))
        });
        titleLine.Children.Add(new TextBlock { Text = snap.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        info.Children.Add(titleLine);

        string spec = snap.Transport == DeviceTransport.RobobloqUsb
            ? $"USB · {snap.LedCount} LEDs · {snap.Status}"
            : $"Bluetooth LE · {snap.Status}";
        info.Children.Add(new TextBlock { Text = spec, Style = (Style)Application.Current.Resources["MutedCaptionStyle"] });

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (groups.Count <= 1)
        {
            var grp = groups.FirstOrDefault() ?? AppController.Current.Engine.EnsureDefaultSyncGroup();
            var linkBtn = new Button { Content = $"Link to {grp.Name}" };
            linkBtn.Click += (_, _) => AppController.Current.Engine.SetDeviceSyncGroup(snap.Id, grp.Id);
            right.Children.Add(linkBtn);
        }
        else
        {
            var pick = new ComboBox { MinWidth = 150, SelectedIndex = 0 };
            foreach (var g in groups) pick.Items.Add(new ComboBoxItem { Content = g.Name, Tag = g.Id });
            var linkBtn = new Button { Content = "Link" };
            linkBtn.Click += (_, _) =>
            {
                if ((pick.SelectedItem as ComboBoxItem)?.Tag is string gid)
                    AppController.Current.Engine.SetDeviceSyncGroup(snap.Id, gid);
            };
            right.Children.Add(pick);
            right.Children.Add(linkBtn);
        }

        Grid.SetColumn(info, 0);
        Grid.SetColumn(right, 1);
        grid.Children.Add(info);
        grid.Children.Add(right);
        rowCard.Child = grid;
        return rowCard;
    }

    private async void OnCreateGroupClick(object sender, RoutedEventArgs e)
    {
        var nameBox = new TextBox
        {
            Header = "Group name",
            PlaceholderText = "e.g., Desk + Room Strip",
            Text = $"Sync Group {AppController.Current.Settings.SyncGroups.Count + 1}"
        };
        var dlg = new ContentDialog
        {
            Title = "Create Sync Group",
            Content = nameBox,
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary)
        {
            var created = AppController.Current.Engine.CreateSyncGroup(nameBox.Text);
            GroupsInfoBar.Message = $"Created sync group '{created.Name}'.";
            GroupsInfoBar.Severity = InfoBarSeverity.Success;
            GroupsInfoBar.IsOpen = true;
            RebuildPage();
        }
    }

    private static string FormatOffsetMs(int ms) => ms > 0 ? $"+{ms} ms" : $"{ms} ms";
}
