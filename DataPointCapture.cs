#region Using declarations
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.Gui.Tools;
using NinjaTrader.Data;
using NinjaTrader.Gui.Chart;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.DrawingTools;
#endregion

namespace NinjaTrader.NinjaScript.Indicators
{
    public class DataPointCapture : Indicator
    {
        private readonly ObservableCollection<Row> rows = new ObservableCollection<Row>();
        private readonly List<string> markerTags = new List<string>();
        private bool captureOn, quickSnap = true, mouseHooked, keyHooked, triedShow;
        private ControlWindow win;
        private DispatcherTimer createTimer;

        [NinjaScriptProperty]
        [Display(Name = "Time Format", Order = 0, GroupName = "Parameters")]
        public string TimeFormat { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use tick series (heavier)", Order = 1, GroupName = "Parameters")]
        public bool UseTickSeries { get; set; }

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "DataPointCapture";
                Calculate = Calculate.OnEachTick;
                IsOverlay = true;
                DrawOnPricePanel = true;
                DisplayInDataBox = false;
                IsSuspendedWhileInactive = true;
                TimeFormat = "HH:mm:ss";
                UseTickSeries = false;
            }
            else if (State == State.Configure)
            {
                if (UseTickSeries) { try { AddDataSeries(BarsPeriodType.Tick, 1); } catch { } }
                try { AddDataSeries(BarsPeriodType.Second, 1); } catch { }
            }
            else if (State == State.Historical)
            {
                HookMouse();
                HookKeys();
                StartCreateTimer();
            }
            else if (State == State.Terminated)
            {
                StopCreateTimer();
                UnhookMouse();
                UnhookKeys();
                ClearMarkers();
                CloseWindow();
            }
        }

        protected override void OnBarUpdate()
        {
            if (!triedShow && ChartControl != null && !IsIndicatorsDialogOpen())
            {
                triedShow = true;
                ForceShowWindow();
            }
        }

        private void StartCreateTimer()
        {
            if (ChartControl == null || createTimer != null) return;
            createTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };
            createTimer.Tick += (_, __) => EnsureWindow();
            createTimer.Start();
        }
        private void StopCreateTimer()
        {
            if (createTimer == null) return;
            try { createTimer.Stop(); } catch { }
            createTimer = null;
        }
        private bool IsIndicatorsDialogOpen()
        {
            try
            {
                if (Application.Current == null) return false;
                foreach (Window w in Application.Current.Windows)
                {
                    var t = (w.Title ?? "").ToLowerInvariant();
                    if (t.Contains("indicator")) return true;
                }
            }
            catch { }
            return false;
        }
        private void EnsureWindow()
        {
            if (win != null || ChartControl == null) return;
            if (IsIndicatorsDialogOpen()) return;

            ChartControl.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    var owner = Window.GetWindow(ChartControl) as Window;
                    win = new ControlWindow(
                        toggle: () => { captureOn = !captureOn; win?.SetCapture(captureOn); },
                        copy:   CopyAll,
                        clear:  () => { rows.Clear(); win?.SetCount(0); ClearMarkers(); },
                        save:   SaveCsv,
                        toggleQuickSnap: on => { quickSnap = on; }
                    )
                    {
                        Width = 500,
                        Height = 160,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = 100, Top = 100,
                        Owner = owner,
                        ShowInTaskbar = false
                    };
                    win.SetQuickSnap(quickSnap);
                    win.Show();
                    win.SetCapture(captureOn);
                    win.SetCount(rows.Count);
                    StopCreateTimer();
                }
                catch { }
            }));
        }
        private void ForceShowWindow()
        {
            if (ChartControl == null) return;
            ChartControl.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (win == null) EnsureWindow();
                if (win != null)
                {
                    win.Left = 100; win.Top = 100;
                    win.Topmost = true; win.Show(); win.Activate(); win.Topmost = false;
                }
            }));
        }
        private void CloseWindow()
        {
            if (win == null) return;
            try { win.Close(); } catch { }
            win = null;
        }

        private void HookMouse()
        {
            if (mouseHooked || ChartControl == null) return;
            ChartControl.PreviewMouseLeftButtonDown += OnChartMouseLeftButtonDown;
            mouseHooked = true;
        }
        private void UnhookMouse()
        {
            if (!mouseHooked || ChartControl == null) return;
            ChartControl.PreviewMouseLeftButtonDown -= OnChartMouseLeftButtonDown;
            mouseHooked = false;
        }
        private void HookKeys()
        {
            if (keyHooked || ChartControl == null) return;
            ChartControl.PreviewKeyDown += OnChartPreviewKeyDown;
            keyHooked = true;
        }
        private void UnhookKeys()
        {
            if (!keyHooked || ChartControl == null) return;
            ChartControl.PreviewKeyDown -= OnChartPreviewKeyDown;
            keyHooked = false;
        }

        private void OnChartPreviewKeyDown(object s, KeyEventArgs e)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) &&
                Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                if (e.Key == Key.C) { CopyAll(); e.Handled = true; }
                if (e.Key == Key.X) { rows.Clear(); win?.SetCount(0); ClearMarkers(); e.Handled = true; }
                if (e.Key == Key.S) { SaveCsv(); e.Handled = true; }
                if (e.Key == Key.T) { captureOn = !captureOn; win?.SetCapture(captureOn); e.Handled = true; }
                if (e.Key == Key.W) { ForceShowWindow(); e.Handled = true; }
            }
        }

        private void OnChartMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!captureOn || ChartControl == null || ChartBars == null) return;

            var panel = ChartControl.ChartPanels[ChartBars.Panel];
            int barIndex = ChartBars.GetBarIdxByX(ChartControl, (int)e.GetPosition(panel).X);
            if (barIndex < 0 || barIndex >= Bars.Count) return;

            double o = Bars.GetOpen(barIndex);
            double h = Bars.GetHigh(barIndex);
            double l = Bars.GetLow(barIndex);
            double c = Bars.GetClose(barIndex);

            if (quickSnap)
            {
                bool sh = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                bool ct = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
                bool al = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);

                string which; double price;
                if (sh)      { which = "High";  price = h; }
                else if (ct) { which = "Low";   price = l; }
                else if (al) { which = "Open";  price = o; }
                else         { which = "Close"; price = c; }

                AddPointAndMarker(barIndex, price, which);
                e.Handled = true;
                return;
            }

            Point p = e.GetPosition(panel);
            var menu = new ContextMenu { PlacementTarget = panel };
            void add(string tag, double price) => AddPointAndMarker(barIndex, price, tag);

            menu.Items.Add(MakeItem("Open",  () => add("Open",  o)));
            menu.Items.Add(MakeItem("High",  () => add("High",  h)));
            menu.Items.Add(MakeItem("Low",   () => add("Low",   l)));
            menu.Items.Add(MakeItem("Close", () => add("Close", c)));

            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Relative;
            menu.HorizontalOffset = p.X;
            menu.VerticalOffset   = p.Y;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private MenuItem MakeItem(string text, Action onClick)
        {
            var mi = new MenuItem { Header = text };
            mi.Click += (_, __) => onClick();
            return mi;
        }

        private void AddPointAndMarker(int barIndex, double selectedPrice, string tag)
        {
            DateTime stamp = BarsArray[0].GetTime(barIndex);

            rows.Add(new Row
            {
                Time = stamp.ToString(TimeFormat, CultureInfo.InvariantCulture),
                Timestamp = stamp,
                Price = selectedPrice
            });
            win?.SetCount(rows.Count);

            int rowNum = rows.Count;
            TriggerCustomEvent(_ => DrawMarkerOnNsThread_ByBarIndex(barIndex, selectedPrice, rowNum), null);
        }

        private void DrawMarkerOnNsThread_ByBarIndex(int barIndex, double selectedPrice, int rowNum)
        {
            try
            {
                int b = Math.Max(0, Math.Min(barIndex, CurrentBar));
                int barsAgo = CurrentBar - b;

                string tbase = $"DPC_{b}_{rowNum}";
                string tDot  = tbase + "_dot";
                string tTxt  = tbase + "_txt";

                Draw.Dot(this, tDot, false, barsAgo, selectedPrice, Brushes.DodgerBlue);

                double yLabel = selectedPrice + Instrument.MasterInstrument.TickSize * 3.0;
                Draw.Text(this, tTxt, false, $"#{rowNum}", barsAgo, yLabel, 0,
                          Brushes.Black, new SimpleFont("Segoe UI", 10),
                          TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);

                markerTags.Add(tDot); markerTags.Add(tTxt);

                if (ChartControl != null)
                {
                    ChartControl.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            ChartControl.InvalidateVisual();
                            ChartControl.ChartPanels?[ChartBars.Panel]?.InvalidateVisual();
                        }
                        catch { }
                    }), DispatcherPriority.Render);
                }
            }
            catch { }
        }

        private void ClearMarkers()
        {
            foreach (var tag in markerTags) { try { RemoveDrawObject(tag); } catch { } }
            markerTags.Clear();
        }

        private void CopyAll()
        {
            if (rows.Count == 0) return;

            int capacity = rows.Count * 24;
            var sb = new StringBuilder(capacity);
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                sb.Append(r.Time)
                  .Append('\t')
                  .Append(r.Price.ToString("0.00", CultureInfo.InvariantCulture))
                  .Append(Environment.NewLine);
            }

            string text = sb.ToString();
            if (!FastSetClipboard(text))
                MessageBox.Show("Copied!", "DataPointCapture");
        }

        private bool FastSetClipboard(string text)
        {
            try
            {
                if (ChartControl != null)
                {
                    bool ok = false;
                    ChartControl.Dispatcher.Invoke(() =>
                    {
                        try { Clipboard.SetText(text); ok = true; }
                        catch { ok = false; }
                    }, DispatcherPriority.Send);
                    if (ok) return true;
                }
            }
            catch { }

            for (int i = 0; i < 3; i++)
            {
                try { Clipboard.SetText(text); return true; }
                catch { Thread.Sleep(25); }
            }
            return false;
        }

        private void SaveCsv()
        {
            try
            {
                if (rows.Count == 0) return;

                string dir  = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                string file = Path.Combine(dir, $"DPCapture_{DateTime.Now:yyyyMMdd_HHmmss}.csv");

                var sb = new StringBuilder();
                sb.AppendLine("TIME,PRICE");
                foreach (var r in rows)
                    sb.AppendLine($"{r.Time},=\"{r.Price.ToString("0.00", CultureInfo.InvariantCulture)}\"");

                File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
                try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{file}\""); } catch { }
            }
            catch (Exception ex) { MessageBox.Show($"Save failed:\n{ex.Message}", "DataPointCapture"); }
        }

        public class Row
        {
            public string   Time      { get; set; }
            public DateTime Timestamp { get; set; }
            public double   Price     { get; set; }
        }

        private class ControlWindow : Window
        {
            private readonly Action onToggle, onCopy, onClear, onSave;
            private readonly Action<bool> onQuickSnap;
            private readonly Button toggleBtn;
            private readonly TextBlock countText;
            private readonly CheckBox chkQuick;

            public ControlWindow(Action toggle, Action copy, Action clear, Action save, Action<bool> toggleQuickSnap)
            {
                onToggle = toggle; onCopy = copy; onClear = clear; onSave = save; onQuickSnap = toggleQuickSnap;
                ResizeMode = ResizeMode.CanResizeWithGrip;
                ShowInTaskbar = false;
                Title = "DataPointCapture";

                var root = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(8) };

                var row1 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,0,0,6) };
                toggleBtn = new Button { Content = "Capture: OFF", MinWidth = 130, Margin = new Thickness(0,0,6,0), Padding = new Thickness(10,6,10,6) };
                var btnCopy  = new Button { Content = "Copy",     MinWidth = 90,  Margin = new Thickness(0,0,6,0), Padding = new Thickness(10,6,10,6) };
                var btnClear = new Button { Content = "Clear",    MinWidth = 90,  Margin = new Thickness(0,0,6,0), Padding = new Thickness(10,6,10,6) };
                var btnSave  = new Button { Content = "Save CSV", MinWidth = 110,                          Padding = new Thickness(10,6,10,6) };

                toggleBtn.Click += (_, __) => onToggle();
                btnCopy.Click   += (_, __) => onCopy();
                btnClear.Click  += (_, __) => onClear();
                btnSave.Click   += (_, __) => onSave();

                row1.Children.Add(toggleBtn);
                row1.Children.Add(btnCopy);
                row1.Children.Add(btnClear);
                row1.Children.Add(btnSave);

                var row2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,0,0,6) };
                chkQuick  = new CheckBox { Content = "Quick Snap (single click — Shift=High, Ctrl=Low, Alt=Open)" };
                chkQuick.Checked   += (_, __) => onQuickSnap(true);
                chkQuick.Unchecked += (_, __) => onQuickSnap(false);
                row2.Children.Add(chkQuick);

                countText = new TextBlock { Text = "Rows: 0", Margin = new Thickness(2,2,2,0) };

                root.Children.Add(row1);
                root.Children.Add(row2);
                root.Children.Add(countText);
                Content = root;
            }

            public void SetCapture(bool on)  => toggleBtn.Content = on ? "Capture: ON" : "Capture: OFF";
            public void SetCount(int n)      => countText.Text   = $"Rows: {n}";
            public void SetQuickSnap(bool on) { chkQuick.IsChecked = on; }
        }
    }
}
