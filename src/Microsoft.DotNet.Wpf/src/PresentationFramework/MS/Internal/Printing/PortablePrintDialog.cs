// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#if !DONOTREFPRINTINGASMMETA

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Printing;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace MS.Internal.Printing
{
    /// <summary>
    /// The print dialog of macOS and Linux: printer, paper, orientation, colour, sides, copies and pages. It is the counterpart of
    /// <see cref="Win32PrintDialog"/>, drawn by WPF in the theme of the application, and offers what the chosen queue can do.
    /// </summary>
    internal sealed class PortablePrintDialog
    {
        private const double DialogWidth = 460;

        private readonly ComboBox _printers = new ComboBox();
        private readonly ComboBox _paper = new ComboBox();
        private readonly ComboBox _orientation = new ComboBox();
        private readonly ComboBox _color = new ComboBox();
        private readonly ComboBox _sides = new ComboBox();
        private readonly TextBox _copies = new TextBox();
        private readonly TextBox _pages = new TextBox();
        private readonly RadioButton _allPages = new RadioButton { Content = SR.PrintDialog_All };
        private readonly RadioButton _currentPage = new RadioButton { Content = SR.PrintDialog_CurrentPage };
        private readonly RadioButton _selectedPages = new RadioButton { Content = SR.PrintDialog_Selection };
        private readonly RadioButton _userPages = new RadioButton { Content = SR.PrintDialog_PageRange };
        private readonly Button _print = new Button { Content = SR.PrintDialog_Print, IsDefault = true };
        private int _maximumCopies = 1;

        internal PrintTicket PrintTicket { get; set; }

        internal PrintQueue PrintQueue { get; set; }

        internal uint MinPage { get; set; } = 1;

        internal uint MaxPage { get; set; } = 9999;

        internal PageRangeSelection PageRangeSelection { get; set; }

        internal PageRange PageRange { get; set; }

        internal bool PageRangeEnabled { get; set; }

        internal bool SelectedPagesEnabled { get; set; }

        internal bool CurrentPageEnabled { get; set; }

        /// <summary>Shows the dialog. True if the user chose to print; the properties then have what was chosen.</summary>
        internal bool ShowDialog()
        {
            List<PrintQueue> queues = GetQueues(out string problem);
            if (queues.Count == 0)
            {
                MessageBox.Show(problem, SR.PrintDialog_Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }

            Window dialog = CreateWindow(queues);
            if (dialog.ShowDialog() != true)
            {
                return false;
            }

            ReadChoices();
            return true;
        }

        private static List<PrintQueue> GetQueues(out string problem)
        {
            var queues = new List<PrintQueue>();
            problem = SR.PrintDialog_NoPrinters;
            try
            {
                using (var server = new LocalPrintServer())
                {
                    foreach (PrintQueue queue in server.GetPrintQueues())
                    {
                        queues.Add(queue);
                    }
                }
            }
            catch (Exception e) when (!CriticalExceptions.IsCriticalException(e))
            {
                // No print service, or it does not answer.
                problem = SR.Format(SR.PrintDialog_PrintersUnreadable, e.Message);
            }

            return queues;
        }

        private Window CreateWindow(List<PrintQueue> queues)
        {
            var dialog = new Window
            {
                Title = SR.PrintDialog_Title,
                Width = DialogWidth,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
            };
            dialog.SetResourceReference(Control.BackgroundProperty, SystemColors.WindowBrushKey);
            dialog.SetResourceReference(Control.ForegroundProperty, SystemColors.WindowTextBrushKey);
            dialog.Owner = PortableMessageBoxDialog.ResolveOwner(null);
            dialog.WindowStartupLocation = dialog.Owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;

            var rows = new Grid { Margin = new Thickness(24, 20, 24, 20) };
            rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            AddRow(rows, SR.PrintDialog_Printer, _printers);
            AddRow(rows, SR.PrintDialog_PaperSize, _paper);
            AddRow(rows, SR.PrintDialog_Orientation, _orientation);
            AddRow(rows, SR.PrintDialog_Color, _color);
            AddRow(rows, SR.PrintDialog_TwoSided, _sides);
            _copies.Width = 64;
            _copies.HorizontalAlignment = HorizontalAlignment.Left;
            AddRow(rows, SR.PrintDialog_Copies, _copies);
            AddRow(rows, SR.PrintDialog_Pages, CreatePageChoices());

            var cancel = new Button { Content = SR.PrintDialog_Cancel, IsCancel = true };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            foreach (Button button in new[] { _print, cancel })
            {
                button.MinWidth = 88;
                button.MinHeight = 30;
                button.Margin = new Thickness(8, 0, 0, 0);
                button.Padding = new Thickness(12, 3, 12, 3);
                buttons.Children.Add(button);
            }
            _print.Click += delegate { dialog.DialogResult = true; };
            rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(buttons, rows.RowDefinitions.Count - 1);
            Grid.SetColumnSpan(buttons, 2);
            rows.Children.Add(buttons);
            dialog.Content = rows;

            _copies.Text = Math.Max(1, PrintTicket?.CopyCount ?? 1).ToString(CultureInfo.CurrentCulture);
            foreach (PrintQueue queue in queues)
            {
                string name = queue.IsOffline ? SR.Format(SR.PrintDialog_Offline, queue.Name) : queue.Name;
                Add(_printers, name, queue, PrintQueue != null && queue.FullName == PrintQueue.FullName);
            }
            SelectFirstIfNone(_printers);
            FillFromQueue();
            // The queue offers its paper and the rest; the choices made so far stay where the next queue has them too.
            _printers.SelectionChanged += delegate
            {
                PrintTicket = CreateTicket();
                FillFromQueue();
            };
            _copies.TextChanged += delegate { UpdatePrintButton(); };
            _pages.TextChanged += delegate { _userPages.IsChecked = true; UpdatePrintButton(); };
            _allPages.Checked += delegate { UpdatePrintButton(); };
            _currentPage.Checked += delegate { UpdatePrintButton(); };
            _selectedPages.Checked += delegate { UpdatePrintButton(); };
            _userPages.Checked += delegate { UpdatePrintButton(); };
            UpdatePrintButton();
            return dialog;
        }

        private StackPanel CreatePageChoices()
        {
            _currentPage.IsEnabled = CurrentPageEnabled;
            _selectedPages.IsEnabled = SelectedPagesEnabled;
            _userPages.IsEnabled = _pages.IsEnabled = PageRangeEnabled;
            _pages.Width = 96;
            _pages.Margin = new Thickness(8, 0, 0, 0);
            AutomationProperties.SetName(_pages, SR.PrintDialog_PageRangeName);
            if (PageRange.PageFrom > 0)
            {
                _pages.Text = PageRange.PageFrom == PageRange.PageTo
                    ? PageRange.PageFrom.ToString(CultureInfo.CurrentCulture)
                    : string.Format(CultureInfo.CurrentCulture, "{0}-{1}", PageRange.PageFrom, PageRange.PageTo);
            }

            RadioButton chosen = PageRangeSelection switch
            {
                PageRangeSelection.CurrentPage => _currentPage,
                PageRangeSelection.SelectedPages => _selectedPages,
                PageRangeSelection.UserPages => _userPages,
                _ => _allPages,
            };
            (chosen.IsEnabled ? chosen : _allPages).IsChecked = true;

            var range = new StackPanel { Orientation = Orientation.Horizontal, Children = { _userPages, _pages } };
            var choices = new StackPanel();
            foreach (FrameworkElement choice in new FrameworkElement[] { _allPages, _currentPage, _selectedPages, range })
            {
                choice.Margin = new Thickness(0, 2, 0, 2);
                choices.Children.Add(choice);
            }
            // The range is in a panel of its own, so the buttons need a common group.
            foreach (RadioButton button in new[] { _allPages, _currentPage, _selectedPages, _userPages })
            {
                button.GroupName = "Pages";
                button.VerticalContentAlignment = VerticalAlignment.Center;
            }
            return choices;
        }

        private static void AddRow(Grid rows, string text, FrameworkElement element)
        {
            int row = rows.RowDefinitions.Count;
            rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new Label { Content = text, Padding = new Thickness(0, 4, 12, 4) };
            if (element is Control control)
            {
                label.Target = control;
                label.VerticalAlignment = VerticalAlignment.Center;
                AutomationProperties.SetLabeledBy(control, label);
            }
            element.Margin = new Thickness(0, 4, 0, 4);
            Grid.SetRow(label, row);
            Grid.SetRow(element, row);
            Grid.SetColumn(element, 1);
            rows.Children.Add(label);
            rows.Children.Add(element);
        }

        private void FillFromQueue()
        {
            var queue = (PrintQueue)Value(_printers);
            PrintTicket defaults = null;
            PrintCapabilities capabilities = null;
            try
            {
                capabilities = queue.GetPrintCapabilities();
                defaults = queue.UserPrintTicket ?? queue.DefaultPrintTicket;
            }
            catch (Exception e) when (!CriticalExceptions.IsCriticalException(e))
            {
                // A queue that does not answer offers nothing to choose; printing to it reports the fault.
            }

            _paper.Items.Clear();
            foreach (PageMediaSize size in (IEnumerable<PageMediaSize>)capabilities?.PageMediaSizeCapability ?? Array.Empty<PageMediaSize>())
            {
                Add(_paper, GetPaperName(size), size, IsSameSize(size, PrintTicket?.PageMediaSize));
            }
            if (_paper.SelectedIndex < 0)
            {
                foreach (ComboBoxItem item in _paper.Items)
                {
                    if (IsSameSize((PageMediaSize)item.Tag, defaults?.PageMediaSize)) item.IsSelected = true;
                }
            }

            Fill(_orientation, capabilities?.PageOrientationCapability, PrintTicket?.PageOrientation, defaults?.PageOrientation, static value => value switch
            {
                PageOrientation.Portrait => SR.PrintDialog_Portrait,
                PageOrientation.Landscape => SR.PrintDialog_Landscape,
                _ => null,
            });
            Fill(_color, capabilities?.OutputColorCapability, PrintTicket?.OutputColor, defaults?.OutputColor, static value => value switch
            {
                OutputColor.Color => SR.PrintDialog_InColor,
                OutputColor.Grayscale => SR.PrintDialog_Grayscale,
                OutputColor.Monochrome => SR.PrintDialog_Monochrome,
                _ => null,
            });
            Fill(_sides, capabilities?.DuplexingCapability, PrintTicket?.Duplexing, defaults?.Duplexing, static value => value switch
            {
                Duplexing.OneSided => SR.PrintDialog_OneSided,
                Duplexing.TwoSidedLongEdge => SR.PrintDialog_LongEdge,
                Duplexing.TwoSidedShortEdge => SR.PrintDialog_ShortEdge,
                _ => null,
            });
            foreach (ComboBox box in new[] { _paper, _orientation, _color, _sides })
            {
                SelectFirstIfNone(box);
                box.IsEnabled = box.Items.Count > 1;
            }
            _maximumCopies = Math.Max(1, capabilities?.MaxCopyCount ?? 1);
            UpdatePrintButton();
        }

        private static void Fill<T>(ComboBox box, IEnumerable<T> values, T? chosen, T? standard, Func<T, string> getName) where T : struct
        {
            box.Items.Clear();
            ComboBoxItem fallback = null;
            foreach (T value in values ?? Array.Empty<T>())
            {
                if (getName(value) is not { } name) continue;
                ComboBoxItem item = Add(box, name, value, chosen.HasValue && value.Equals(chosen.Value));
                if (standard.HasValue && value.Equals(standard.Value)) fallback = item;
            }
            if (box.SelectedIndex < 0 && fallback != null) fallback.IsSelected = true;
        }

        private static ComboBoxItem Add(ComboBox box, string name, object value, bool isSelected)
        {
            var item = new ComboBoxItem { Content = name, Tag = value };
            box.Items.Add(item);
            if (isSelected) box.SelectedItem = item;
            return item;
        }

        private static void SelectFirstIfNone(ComboBox box)
        {
            if (box.SelectedIndex < 0 && box.Items.Count > 0) box.SelectedIndex = 0;
        }

        private static object Value(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag;

        private void UpdatePrintButton() =>
            _print.IsEnabled = Value(_printers) != null && TryReadCopies(out _) && (_userPages.IsChecked != true || TryReadRange(_pages.Text, MinPage, MaxPage, out _));

        private bool TryReadCopies(out int copies) =>
            int.TryParse(_copies.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out copies) && copies >= 1 && copies <= _maximumCopies;

        /// <summary>Reads "3" or "3-7", both ends within the pages that there are.</summary>
        internal static bool TryReadRange(string text, uint minimum, uint maximum, out PageRange range)
        {
            range = default;
            string[] parts = (text ?? string.Empty).Split('-', '–');
            if (parts.Length > 2 ||
                !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.CurrentCulture, out int from) ||
                !int.TryParse(parts[^1], NumberStyles.Integer, CultureInfo.CurrentCulture, out int to) ||
                from < 1 || to < from || from < minimum || to > maximum)
            {
                return false;
            }

            range = new PageRange(from, to);
            return true;
        }

        // What is chosen in the dialog, over the settings of the ticket that the dialog does not show.
        private PrintTicket CreateTicket()
        {
            PrintTicket ticket = PrintTicket?.Clone() ?? new PrintTicket();
            if (Value(_paper) is PageMediaSize size) ticket.PageMediaSize = size;
            if (Value(_orientation) is PageOrientation orientation) ticket.PageOrientation = orientation;
            if (Value(_color) is OutputColor color) ticket.OutputColor = color;
            if (Value(_sides) is Duplexing sides) ticket.Duplexing = sides;
            if (TryReadCopies(out int copies)) ticket.CopyCount = copies;
            return ticket;
        }

        private void ReadChoices()
        {
            PrintTicket = CreateTicket();
            PrintQueue = (PrintQueue)Value(_printers);
            PageRangeSelection = _userPages.IsChecked == true ? PageRangeSelection.UserPages
                : _currentPage.IsChecked == true ? PageRangeSelection.CurrentPage
                : _selectedPages.IsChecked == true ? PageRangeSelection.SelectedPages
                : PageRangeSelection.AllPages;
            if (PageRangeSelection == PageRangeSelection.UserPages && TryReadRange(_pages.Text, MinPage, MaxPage, out PageRange range))
            {
                PageRange = range;
            }
        }

        private static bool IsSameSize(PageMediaSize left, PageMediaSize right)
        {
            if (left == null || right == null) return false;
            if (left.PageMediaSizeName.HasValue && left.PageMediaSizeName == right.PageMediaSizeName) return true;
            return left.Width is { } width && left.Height is { } height && right.Width is { } otherWidth && right.Height is { } otherHeight &&
                Math.Abs(width - otherWidth) < 1 && Math.Abs(height - otherHeight) < 1;
        }

        /// <summary>"ISOA4" is shown as "A4 (210 × 297 mm)", "NorthAmericaLetter" as "Letter (8.5 × 11 in)".</summary>
        internal static string GetPaperName(PageMediaSize size)
        {
            string name = size.PageMediaSizeName?.ToString() ?? string.Empty;
            bool isAmerican = name.StartsWith("NorthAmerica", StringComparison.Ordinal);
            if (isAmerican) name = name.Substring("NorthAmerica".Length);
            else if (name.StartsWith("ISO", StringComparison.Ordinal)) name = name.Substring("ISO".Length);
            if (size.Width is not { } width || size.Height is not { } height) return name;
            string dimensions = isAmerican
                ? string.Format(CultureInfo.CurrentCulture, "{0:0.##} × {1:0.##} in", width / 96, height / 96)
                : string.Format(CultureInfo.CurrentCulture, "{0:0} × {1:0} mm", width / 96 * 25.4, height / 96 * 25.4);
            return name.Length == 0 ? dimensions : name + " (" + dimensions + ")";
        }
    }
}
#endif
