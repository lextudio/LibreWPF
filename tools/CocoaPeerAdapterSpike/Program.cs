using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Collections.ObjectModel;
using System.Windows.Data;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.ProGPU;
using System.Windows.Controls;
using System.Windows.Media.ProGPU;
using System.Windows.Media.ProGPU.Platform;
using System.Windows.Threading;
using ProGPU.Wpf.Interop;

namespace CocoaPeerAdapterSpike;

/// <summary>
/// Spike harness for <see cref="PortableAccessibilityPeerSource"/> and the host bridge.
///
/// Headless mode: builds a real WPF control tree, measures/arranges it and checks
/// the accessibility snapshot.
///
/// <c>--ax</c> mode: composes both proven halves. It hosts a real AppKit window,
/// publishes the WPF peer snapshot through the linked Cocoa accessibility bridge,
/// and queries the process's own AX tree from a background thread, including
/// AXPress round-trips.
/// </summary>
internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            ProGpuWpfNativeMediaServices.Initialize();
            Ui ui = BuildUi();
            bool ax = args.Contains("--ax");
            bool audit = args.Contains("--audit");
            if (ax && audit)
            {
                Console.Error.WriteLine("--ax and --audit are separate modes; pass one.");
                return 2;
            }
            if (audit) return NativeComposition.RunAudit(ui);
            if (ax) return NativeComposition.Run(ui);
            RunHeadless(ui);
            return Environment.ExitCode;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private sealed class MenuRolePeer(FrameworkElement owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() =>
            AutomationControlType.Menu;
    }

    internal sealed class HeadingTextBlock : TextBlock
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new HeadingPeer(this);

        private sealed class HeadingPeer(TextBlock owner) : TextBlockAutomationPeer(owner)
        {
            protected override AutomationHeadingLevel GetHeadingLevelCore() => AutomationHeadingLevel.Level1;
        }
    }

    internal sealed class Ui
    {
        internal required Grid Panel { get; init; }
        internal required Button Button { get; init; }
        internal required TextBox Field { get; init; }
        internal required CheckBox Check { get; init; }
        internal required PasswordBox Password { get; init; }
        internal required ListBox List { get; init; }
        internal required TextBlock Status { get; init; }
        internal required Slider Slider { get; init; }
        internal required Expander Expander { get; init; }
        internal required HeadingTextBlock Heading { get; init; }
        internal required TextBlock ContentTitle { get; init; }
        private int _clicks;

        internal int Clicks => _clicks;

        internal void RecordClick() => Interlocked.Increment(ref _clicks);
    }

    private static Ui BuildUi()
    {
        var panel = new Grid { Width = 600, Height = 400 };
        var button = new Button
        {
            Content = "Press me",
            Width = 120,
            Height = 32,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(20, 20, 0, 0),
        };
        var field = new TextBox
        {
            Text = "hello",
            Width = 200,
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(20, 70, 0, 0),
        };
        AutomationProperties.SetName(field, "Name");
        AutomationProperties.SetLiveSetting(field, AutomationLiveSetting.Polite);
        AutomationProperties.SetHelpText(button, "Adds an item");
        var password = new PasswordBox
        {
            Password = "hunter2",
            Width = 200,
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(20, 300, 0, 0),
        };
        AutomationProperties.SetName(password, "Password");
        var check = new CheckBox
        {
            Content = "Enable",
            Width = 120,
            Height = 24,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(20, 110, 0, 0),
        };
        var list = new ListBox
        {
            Width = 200,
            Height = 90,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(20, 150, 0, 0),
        };
        list.Items.Add("one");
        list.Items.Add("two");
        list.SelectedIndex = 0;
        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = 35,
            SmallChange = 1,
            Width = 200,
            Height = 24,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(20, 340, 0, 0),
        };
        AutomationProperties.SetName(slider, "Progress");
        var heading = new HeadingTextBlock
        {
            Text = "Section",
            Width = 200,
            Height = 24,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(20, 450, 0, 0),
        };
        AutomationProperties.SetName(heading, "Section");
        var readOnlyCombo = new ComboBox
        {
            Width = 200,
            Height = 24,
            Margin = new Thickness(320, 20, 0, 0),
            ItemsSource = new[] { "one", "two" },
            SelectedIndex = 0,
        };
        var editableCombo = new ComboBox
        {
            Width = 200,
            Height = 24,
            Margin = new Thickness(320, 50, 0, 0),
            IsEditable = true,
            Text = "free",
        };
        AutomationProperties.SetName(readOnlyCombo, "Read only combo");
        AutomationProperties.SetName(editableCombo, "Editable combo");
        var templated = new ListBox
        {
            Width = 220,
            Height = 50,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(20, 500, 0, 0),
            ItemsSource = new[] { "templated" },
        };
        var rowTemplate = new DataTemplate(typeof(string));
        var rowFactory = new FrameworkElementFactory(typeof(StackPanel));
        rowFactory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var labelFactory = new FrameworkElementFactory(typeof(TextBlock));
        labelFactory.SetBinding(TextBlock.TextProperty, new Binding());
        labelFactory.SetValue(FrameworkElement.WidthProperty, 100d);
        rowFactory.AppendChild(labelFactory);
        var actionFactory = new FrameworkElementFactory(typeof(Button));
        actionFactory.SetValue(ContentControl.ContentProperty, "Row action");
        actionFactory.SetValue(FrameworkElement.WidthProperty, 90d);
        actionFactory.SetValue(FrameworkElement.HeightProperty, 20d);
        rowFactory.AppendChild(actionFactory);
        rowTemplate.VisualTree = rowFactory;
        templated.ItemTemplate = rowTemplate;
        var expander = new Expander
        {
            Header = "More",
            Content = new TextBlock { Text = "expanded content" },
            IsExpanded = false,
            Width = 200,
            Height = 60,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(20, 380, 0, 0),
        };
        AutomationProperties.SetName(expander, "More");
        var status = new TextBlock
        {
            Text = "idle",
            Width = 200,
            Height = 20,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(20, 260, 0, 0),
        };
        AutomationProperties.SetName(status, "Status");
        var contentTitle = new TextBlock
        {
            Text = "Content title",
            Width = 160,
            Height = 20,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(320, 120, 0, 0),
        };
        var nameLabel = new TextBlock
        {
            Text = "Name label",
            Width = 100,
            Height = 20,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(20, 560, 0, 0),
        };
        AutomationProperties.SetLabeledBy(field, nameLabel);

        field.SelectionStart = 1;
        field.SelectionLength = 3;

        panel.Children.Add(button);
        panel.Children.Add(field);
        panel.Children.Add(password);
        panel.Children.Add(check);
        panel.Children.Add(list);
        panel.Children.Add(status);
        panel.Children.Add(slider);
        panel.Children.Add(expander);
        panel.Children.Add(heading);
        panel.Children.Add(nameLabel);
        panel.Children.Add(contentTitle);
        panel.Children.Add(templated);
        panel.Children.Add(readOnlyCombo);
        panel.Children.Add(editableCombo);

        panel.Measure(new Size(600, 400));
        panel.Arrange(new Rect(0, 0, 600, 400));
        panel.UpdateLayout();

        var ui = new Ui
        {
            Panel = panel,
            Button = button,
            Field = field,
            Check = check,
            Password = password,
            List = list,
            Status = status,
            Slider = slider,
            Expander = expander,
            Heading = heading,
            ContentTitle = contentTitle,
        };
        button.Click += (_, _) => ui.RecordClick();
        return ui;
    }

    private static void RunHeadless(Ui ui)
    {
        var source = new PortableAccessibilityPeerSource(ui.Panel);
        var nodes = source.CreateNodes();
        Console.WriteLine($"nodes={nodes.Count}");
        foreach (var node in nodes)
        {
            Console.WriteLine(
                $"{node.Id} role={node.Role} label='{node.Label}' value='{node.Value}' " +
                $"frame=({node.Frame.X:F0},{node.Frame.Y:F0},{node.Frame.Width:F0},{node.Frame.Height:F0}) " +
                $"parent={node.ParentId ?? "-"} enabled={node.Enabled}");
        }

        var failures = new List<string>();
        var buttonNode = nodes.FirstOrDefault(n => n.Role == PortableAccessibilityRole.Button && n.Label == "Press me");
        var fieldNode = nodes.FirstOrDefault(n =>
            n.Role == PortableAccessibilityRole.TextField && n.Label == "Name");
        var passwordNode = nodes.FirstOrDefault(n =>
            n.Role == PortableAccessibilityRole.TextField && n.Label == "Password");
        var checkNode = nodes.FirstOrDefault(n => n.Role == PortableAccessibilityRole.CheckBox);
        var listNode = nodes.FirstOrDefault(n => n.Role == PortableAccessibilityRole.List);
        var statusNode = nodes.FirstOrDefault(n => n.Role == PortableAccessibilityRole.StaticText && n.Label == "Status");

        if (buttonNode == default) failures.Add("button missing");
        if (fieldNode == default) failures.Add("text field missing");
        if (checkNode == default) failures.Add("check box missing");
        if (listNode == default) failures.Add("list missing");
        if (statusNode == default) failures.Add("status text missing");
        if (fieldNode != default && fieldNode.Value != "hello") failures.Add($"field value '{fieldNode.Value}'");
        if (fieldNode != default && fieldNode.Label != "Name") failures.Add($"field label '{fieldNode.Label}'");
        if (fieldNode != default && fieldNode.LiveSetting != 1) failures.Add($"field live setting {fieldNode.LiveSetting}");
        if (passwordNode == default) failures.Add("password field missing");
        if (passwordNode != default && !passwordNode.IsSecure) failures.Add("password field not secure");
        if (passwordNode != default && !string.IsNullOrEmpty(passwordNode.Value)) failures.Add("password value leaked");
        if (fieldNode != default && fieldNode.SelectionStart != 1) failures.Add($"selection start {fieldNode.SelectionStart}");
        var labelNode = nodes.FirstOrDefault(n => n.Label == "Name label");
        if (labelNode == default) failures.Add("labeled-by label missing");
        else if (fieldNode != default && fieldNode.LabelledBy != labelNode.Id)
            failures.Add($"field labelled-by '{fieldNode.LabelledBy}'");
        if (fieldNode != default && fieldNode.SelectionLength != 3) failures.Add($"selection length {fieldNode.SelectionLength}");
        var sliderNode = nodes.FirstOrDefault(n =>
            n.Role == PortableAccessibilityRole.Slider && n.Label == "Progress");
        if (sliderNode == default) failures.Add("slider missing");
        if (sliderNode != default && sliderNode.Value != "35") failures.Add($"slider value '{sliderNode.Value}'");
        var expanderNode = nodes.FirstOrDefault(n =>
            n.Role == PortableAccessibilityRole.DisclosureTriangle && n.Label == "More");
        if (expanderNode == default) failures.Add("expander missing");
        if (expanderNode != default && expanderNode.IsExpanded != false)
            failures.Add($"expander initial state {expanderNode.IsExpanded}");
        var headingNode = nodes.FirstOrDefault(n =>
            n.Role == PortableAccessibilityRole.Header && n.Label == "Section");
        if (headingNode == default) failures.Add("heading missing");
        if (headingNode != default && headingNode.HeadingLevel != 1)
            failures.Add($"heading level {headingNode.HeadingLevel}");
        var rowAction = nodes.FirstOrDefault(n =>
            n.Role == PortableAccessibilityRole.Button && n.Label == "Row action");
        if (rowAction == default) failures.Add("DataTemplate content button missing");
        var rowText = nodes.FirstOrDefault(n =>
            n.Role == PortableAccessibilityRole.StaticText && n.Label == "templated");
        if (rowText == default) failures.Add("DataTemplate content text missing");
        var combos = nodes.Where(n => n.Role == PortableAccessibilityRole.ComboBox).ToArray();
        if (combos.Length != 2) failures.Add($"combo count {combos.Length}");
        if (combos.Count(n => n.IsEditable) != 1) failures.Add("combo editability flags");
        var readOnlyComboNode = combos.FirstOrDefault(n => !n.IsEditable);
        if (readOnlyComboNode != default)
        {
            // The headless harness has no window, so ComboBox cannot open; it must report
            // failure and leave the revision alone instead of claiming a no-op expand.
            long revisionBeforeExpand = source.Revision;
            if (source.TrySetExpanded(readOnlyComboNode.Id, true))
                failures.Add("headless combo expand should fail");
            if (source.Revision != revisionBeforeExpand)
                failures.Add("headless combo expand changed the revision");
        }

        var tabs = new TabControl { Width = 300, Height = 120 };
        tabs.Items.Add(new TabItem { Header = "First", Content = new Button { Content = "InFirst" } });
        tabs.Items.Add(new TabItem { Header = "Second", Content = new Button { Content = "InSecond" } });
        var tabHost = new StackPanel { Width = 300, Height = 120 };
        tabHost.Children.Add(tabs);
        tabHost.Measure(new Size(300, 120));
        tabHost.Arrange(new Rect(0, 0, 300, 120));
        tabHost.UpdateLayout();
        var tabNodes = new PortableAccessibilityPeerSource(tabHost).CreateNodes();
        var tabGroup = tabNodes.FirstOrDefault(n => n.Role == PortableAccessibilityRole.TabGroup);
        var tabItems = tabNodes.Where(n => n.Role == PortableAccessibilityRole.TabItem).ToArray();
        if (tabGroup == default) failures.Add("tab group missing");
        if (tabItems.Length != 2) failures.Add($"tab item count {tabItems.Length}");
        if (tabItems.Length == 2 && (tabItems[0].Label != "First" || !tabItems[0].IsSelected ||
                                     tabItems[1].IsSelected))
            failures.Add("tab item labels/selection");
        if (tabItems.Any(t => t.ParentId != tabGroup.Id)) failures.Add("tab item parent");
        foreach (var n in tabNodes) Console.WriteLine($"tabs: {n.Id} {n.Role} '{n.Label}' parent={n.ParentId ?? "-"}");

        var calendarHost = new StackPanel { Width = 400, Height = 700 };
        calendarHost.Children.Add(new Calendar { SelectedDate = new DateTime(2026, 11, 30), DisplayDate = new DateTime(2026, 11, 30) });
        var gridHost = new DataGrid { Width = 300, Height = 120, AutoGenerateColumns = false, ItemsSource = new[] { new { A = 1, B = 2, C = 3 } } };
        gridHost.Columns.Add(new DataGridTextColumn { Header = "ColA", Binding = new Binding("A") });
        gridHost.Columns.Add(new DataGridTextColumn { Header = "ColB", Binding = new Binding("B") });
        gridHost.Columns.Add(new DataGridTextColumn { Header = "ColC", Binding = new Binding("C") });
        calendarHost.Children.Add(gridHost);
        var gv = new GridView();
        gv.Columns.Add(new GridViewColumn { Header = "GvA", DisplayMemberBinding = new Binding("A"), Width = 60 });
        gv.Columns.Add(new GridViewColumn { Header = "GvB", DisplayMemberBinding = new Binding("B"), Width = 60 });
        gv.Columns.Add(new GridViewColumn { Header = "GvC", DisplayMemberBinding = new Binding("C"), Width = 60 });
        calendarHost.Children.Add(new ListView { Width = 300, Height = 100, View = gv, ItemsSource = new[] { new { A = 1, B = 2, C = 3 } } });
        calendarHost.Measure(new Size(400, 700));
        calendarHost.Arrange(new Rect(0, 0, 400, 700));
        calendarHost.UpdateLayout();
        var probeSourceCal = new PortableAccessibilityPeerSource(calendarHost);
        static void Dump(DependencyObject d, int depth)
        {
            if (d is System.Windows.Controls.Primitives.ButtonBase bb &&
                string.IsNullOrEmpty(bb.Content?.ToString()))
                Console.WriteLine($"emptybtn {bb.GetType().Name} name={bb.Name} vis={bb.Visibility} size={bb.RenderSize} dc={bb.DataContext} tp={(bb.TemplatedParent as FrameworkElement)?.GetType().Name}");
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++) Dump(System.Windows.Media.VisualTreeHelper.GetChild(d, i), depth + 1);
        }
        Dump(calendarHost, 0);
        var calNodes = probeSourceCal.CreateNodes();
        var headerLabels = calNodes.Where(n => n.Label is "ColA" or "ColB" or "ColC" && n.Role == PortableAccessibilityRole.Button).Select(n => n.Label).ToArray();
        Console.WriteLine("headers: " + string.Join(",", headerLabels));
        if (!headerLabels.SequenceEqual(new[] { "ColA", "ColB", "ColC" })) failures.Add("column header order " + string.Join(",", headerLabels));
        var gvLabels = calNodes.Where(n => n.Label is "GvA" or "GvB" or "GvC" && n.Role == PortableAccessibilityRole.Button).Select(n => n.Label).ToArray();
        Console.WriteLine("gv headers: " + string.Join(",", gvLabels));
        if (!gvLabels.SequenceEqual(new[] { "GvA", "GvB", "GvC" })) failures.Add("grid view header order " + string.Join(",", gvLabels));
        foreach (var n in calNodes)
        {
            if (n.Role == PortableAccessibilityRole.Button && string.IsNullOrEmpty(n.Label))
                Console.WriteLine($"unlabeled button {n.Id} parent={n.ParentId}");
        }

        var menuHost = new StackPanel { Width = 300, Height = 120 };
        var menu = new Menu();
        var fileItem = new MenuItem { Header = "_File" };
        fileItem.Items.Add(new MenuItem { Header = "Save __as" });
        menu.Items.Add(fileItem);
        menuHost.Children.Add(menu);
        menuHost.Children.Add(new Button { Content = "_Go" });
        menuHost.Children.Add(new TextBlock { Text = "snake_case_name" });
        menuHost.Measure(new Size(300, 120));
        menuHost.Arrange(new Rect(0, 0, 300, 120));
        menuHost.UpdateLayout();
        var menuNodes = new PortableAccessibilityPeerSource(menuHost).CreateNodes();
        foreach (var n in menuNodes) Console.WriteLine($"menu: {n.Id} {n.Role} '{n.Label}'");
        if (menuNodes.Any(n => n.Label != null && n.Label.Contains('_') && n.Label != "snake_case_name"))
            failures.Add("access-key underscore leaked into a name");
        if (!menuNodes.Any(n => n.Role == PortableAccessibilityRole.StaticText && n.Label == "snake_case_name"))
            failures.Add("underscores outside AccessText must be kept");
        if (!menuNodes.Any(n => n.Role == PortableAccessibilityRole.StaticText && n.Label == "File"))
            failures.Add("AccessText content label should be exactly 'File'");
        if (PortableAccessibilityPeerSource.StripAccessKey("_File") != "File" ||
            PortableAccessibilityPeerSource.StripAccessKey("Save __as") != "Save _as" ||
            PortableAccessibilityPeerSource.StripAccessKey("A_B_C") != "ABC" ||
            PortableAccessibilityPeerSource.StripAccessKey("plain") != "plain" ||
            PortableAccessibilityPeerSource.StripAccessKey("tail_") != "tail")
            failures.Add("StripAccessKey");
        var idA = new PortableAccessibilityPeerSource(menuHost).CreateNodes().Select(n => n.Id).ToHashSet();
        var idB = new PortableAccessibilityPeerSource(menuHost).CreateNodes().Select(n => n.Id).ToHashSet();
        if (idA.Count == 0 || idA.Overlaps(idB)) failures.Add("ids are not unique across sources");

        var probePanel = new StackPanel { Width = 200, Height = 60 };
        var probeText = new TextBlock { Text = "probe" };
        AutomationProperties.SetName(probeText, "Probe");
        var contentProbe = new TextBlock { Text = "Probe content" };
        probePanel.Children.Add(probeText);
        probePanel.Children.Add(contentProbe);
        probePanel.Measure(new Size(200, 60));
        probePanel.Arrange(new Rect(0, 0, 200, 60));
        probePanel.UpdateLayout();
        int nameNotifications = 0;
        var probeSource = new PortableAccessibilityPeerSource(probePanel);
        probeSource.SetNotificationSink((_, notification) =>
        {
            if (notification == PortableAccessibilityNotification.TitleChanged) nameNotifications++;
        });
        probeSource.CreateNodes();
        AutomationProperties.SetName(probeText, "Probe 2");
        if (nameNotifications != 1) failures.Add($"title notification count {nameNotifications}");
        contentProbe.Text = "Probe content 2";
        if (nameNotifications != 2) failures.Add($"content title notification count {nameNotifications}");
        probePanel.Children.Remove(probeText);
        probePanel.Children.Remove(contentProbe);
        probePanel.UpdateLayout();
        probeSource.CreateNodes();
        AutomationProperties.SetName(probeText, "Probe 3");
        contentProbe.Text = "Probe content 3";
        if (nameNotifications != 2) failures.Add($"pruned title notification count {nameNotifications}");
        probeSource.Dispose();
        AutomationProperties.SetName(probeText, "Probe 4");
        contentProbe.Text = "Probe content 4";
        if (nameNotifications != 2) failures.Add($"disposed title notification count {nameNotifications}");

        var mappedFrame = PortableAccessibilityPeerSource.FrameFromScreen(
            new Point(120, 220), new Point(20, 20), new Size(50, 20), 2, 2, 2, 2);
        if (mappedFrame != new PortableAccessibilityFrame(50, 100, 50, 20))
            failures.Add($"popup frame mapping {mappedFrame}");

        var menuElement = new ContextMenu();
        var menuPeer = new MenuRolePeer(menuElement);
        if (PortableAccessibilityPeerSource.MapRoleForTest(menuPeer, menuElement) !=
            PortableAccessibilityRole.Menu)
            failures.Add("context menu role is not Menu");

        var comboItem = new ComboBoxItem { Content = "mapped" };
        var comboItemPeer = UIElementAutomationPeer.CreatePeerForElement(comboItem);
        if (comboItemPeer == null)
            failures.Add("combo item peer missing");
        else if (PortableAccessibilityPeerSource.MapRoleForTest(comboItemPeer, comboItem)
                 != PortableAccessibilityRole.MenuItem)
            failures.Add("combo item role is not MenuItem");
        if (buttonNode != default && buttonNode.HelpText != "Adds an item")
            failures.Add($"button help '{buttonNode.HelpText}'");

        var items = nodes
            .Where(n => n.Role == PortableAccessibilityRole.ListItem && n.ParentId == listNode.Id)
            .ToList();
        if (items.Count != 2) failures.Add($"expected 2 list items, found {items.Count}");
        if (items.Count == 2 && (!items[0].IsSelected || items[1].IsSelected))
            failures.Add($"list selection {items[0].IsSelected}/{items[1].IsSelected}");
        Console.WriteLine($"list items={items.Count}: {string.Join(", ", items.Select(i => i.Label))}");

        if (buttonNode != default && !source.PerformPress(buttonNode.Id)) failures.Add("button press rejected");
        Drain();
        if (ui.Clicks != 1) failures.Add($"button click count {ui.Clicks}");

        if (checkNode != default && !source.PerformPress(checkNode.Id)) failures.Add("check press rejected");
        Drain();
        if (ui.Check.IsChecked != true) failures.Add($"check state {ui.Check.IsChecked}");

        long revisionBefore = source.Revision;
        var extra = new Button
        {
            Content = "Extra",
            Width = 80,
            Height = 24,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(300, 20, 0, 0),
        };
        ui.Panel.Children.Add(extra);
        ui.Panel.Measure(new Size(600, 400));
        ui.Panel.Arrange(new Rect(0, 0, 600, 400));
        ui.Panel.UpdateLayout();
        Drain();
        Thread.Sleep(300);
        Drain();
        var grown = source.CreateNodes();
        Console.WriteLine($"nodes after add={grown.Count} revision={source.Revision}");
        if (grown.Count != nodes.Count + 1) failures.Add($"node count after add {grown.Count}");
        if (source.Revision <= revisionBefore) failures.Add("revision did not advance after add");

        ui.Panel.Children.Remove(extra);
        ui.Panel.Measure(new Size(600, 400));
        ui.Panel.Arrange(new Rect(0, 0, 600, 400));
        ui.Panel.UpdateLayout();
        Drain();
        Thread.Sleep(300);
        Drain();
        var shrunk = source.CreateNodes();
        Console.WriteLine($"nodes after remove={shrunk.Count}");
        if (shrunk.Count != nodes.Count) failures.Add($"node count after remove {shrunk.Count}");

        if (buttonNode != default)
        {
            PortableAccessibilityFrame frame = buttonNode.Frame;
            if (Math.Abs(frame.X - 20) > 0.5 || Math.Abs(frame.Y - 20) > 0.5 ||
                Math.Abs(frame.Width - 120) > 0.5 || Math.Abs(frame.Height - 32) > 0.5)
                failures.Add($"button frame ({frame.X},{frame.Y},{frame.Width},{frame.Height})");
        }

        var shared = new ObservableCollection<string> { "a", "b" };
        var sharedA = new ListBox { ItemsSource = shared, Width = 100, Height = 40 };
        var sharedB = new ListBox { ItemsSource = shared, Width = 100, Height = 40 };
        ui.Panel.Children.Add(sharedA);
        ui.Panel.Children.Add(sharedB);
        ui.Panel.UpdateLayout();
        source.CreateNodes();
        ui.Panel.Children.Remove(sharedA);
        ui.Panel.UpdateLayout();
        source.CreateNodes();
        long sharedRevision = source.Revision;
        shared.Add("c");
        if (source.Revision <= sharedRevision)
            failures.Add("shared collection lost its remaining subscription");
        ui.Panel.Children.Remove(sharedB);
        ui.Panel.UpdateLayout();
        source.CreateNodes();

        var bulk = new List<Button>();
        for (int i = 0; i < 300; i++)
        {
            var bulkButton = new Button { Content = $"B{i}", Width = 60, Height = 20 };
            bulk.Add(bulkButton);
            ui.Panel.Children.Add(bulkButton);
        }
        ui.Panel.UpdateLayout();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 10; i++) source.CreateNodes();
        stopwatch.Stop();
        Console.WriteLine(
            $"rebuild avg={stopwatch.Elapsed.TotalMilliseconds / 10:F2}ms nodes={source.CreateNodes().Count}");
        foreach (var bulkButton in bulk) ui.Panel.Children.Remove(bulkButton);

        if (failures.Count == 0)
        {
            Console.WriteLine("PASS");
            return;
        }
        foreach (string failure in failures) Console.Error.WriteLine($"FAIL: {failure}");
        Environment.ExitCode = 1;
    }

    internal static void Drain() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
}
