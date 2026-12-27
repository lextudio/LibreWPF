using System.Globalization;
using System.Numerics;
using System.Windows.Media.ProGPU;
using OpenAvalon.Dialogs;
using ProGPU.Text;
using ProGPU.Wpf.Interop;
using Xunit;

namespace ProGPU.Wpf.Tests;

public sealed class WpfPortableDialogServiceTests
{
    [Fact]
    public void AnswersWithThePressedButtonAndClosesTheWindow()
    {
        var view = new View(dialog =>
        {
            Assert.True(dialog.KeyDown(PortableDialogKey.Tab, 0, false));
            Assert.True(dialog.KeyDown(PortableDialogKey.Enter, 0, false));
        });
        int answer = Show(view, new PortableMessageBoxPage("Save the file?", "Editor") { Buttons = 3, Icon = 32, DefaultButton = 1 });

        Assert.Equal(2, answer); // Yes, No, Cancel: one after No
        Assert.Equal(["attach", "update Editor True", "run", "close", "close"], view.Calls);
        Assert.Equal(["Save the file?", "Yes", "No", "Cancel"], view.First.Select(static node => node.Name));
        Assert.Equal("No", Assert.Single(view.First, static node => node.IsFocused).Name);
        Assert.Equal(PortableDialogNodeKind.Text, view.First[0].Kind);
        Assert.InRange(view.Size.Width, 300, 520);
    }

    [Fact]
    public void AWindowThatMustStayGivesNoAnswer()
    {
        var view = new View(static dialog =>
        {
            Assert.False(dialog.Closing());
            Assert.False(dialog.KeyDown(PortableDialogKey.Escape, 0, false));
            dialog.Closed();
        });
        Assert.Equal(-1, Show(view, new PortableMessageBoxPage("Text", "Caption") { Buttons = 4 }));
        Assert.Contains("update Caption False", view.Calls);
    }

    [Fact]
    public void AccessKeysCopyAndScreenReadersWork()
    {
        var view = new View(static dialog =>
        {
            dialog.Copy();
            Assert.True(dialog.SetFocus(0));
            Assert.True(dialog.CharacterDown('N', PortableDialogModifiers.Alt, false));
        });
        Assert.Equal(1, Show(view, new PortableMessageBoxPage("Text", "Caption") { Buttons = 4 }));
        Assert.Contains("Caption", view.Copied);
        Assert.Contains("Text", view.Copied);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(48)]
    [InlineData(64)]
    public void DrawsWithTheOperationsOfTheFramework(int icon)
    {
        var canvas = new Canvas();
        var view = new View(dialog =>
        {
            dialog.SetMaximumSize(new PortableSize(320, 200));
            dialog.Draw(canvas);
            dialog.Invoke(0);
        });
        string text = string.Join('\n', Enumerable.Range(1, 60).Select(static line => $"Line {line}"));
        Assert.Equal(0, Show(view, new PortableMessageBoxPage(text, "Caption") { Icon = icon, RightToLeft = icon == 32 }));

        Assert.True(view.Size.Width <= 320 && view.Size.Height <= 200);
        Assert.Equal(0, canvas.Clips);
        Assert.NotEmpty(canvas.Glyphs);
        // WPF finds the typeface of its own font again.
        Assert.All(canvas.Glyphs, glyphs =>
        {
            Assert.Same(view.Font, glyphs.Font);
            Assert.IsType<TtfFont>(glyphs.NativeFont);
            Assert.Equal(glyphs.Indices.Length, glyphs.Positions.Length);
        });
        Assert.Equal(icon != 0, canvas.Shapes > 0);
    }

    [Fact]
    public void APageOfTheProgramGetsAWindowOfItsOwner()
    {
        WpfPortableDialogService.EnsureRegistered();
        var page = new DialogPage { Heading = "Heading", Buttons = { new DialogButton("Go") }, AllowCancel = true };
        var view = new View(dialog =>
        {
            page.Heading = "Other heading";
            Assert.True(dialog.KeyDown(PortableDialogKey.Enter, 0, false));
        });
        var views = new Views(view);
        using IDisposable registration = PortableWpfServiceRegistry.RegisterDialogViews(views);

        Assert.Same(page.Buttons[0], page.Show(views));

        Assert.Same(views, views.Owner);
        Assert.Equal(["Heading", "Go"], view.First.Select(static node => node.Name));
        Assert.Equal(["attach", "update  True", "run", "update  True", "close", "close"], view.Calls);
    }

    private sealed class Views(View view) : IPortableDialogViewFactory
    {
        public object? Owner { get; private set; }
        public bool HasActiveWindow => false;
        public bool IsOwner(object owner) => ReferenceEquals(owner, this);
        public PortableDialogLook GetLook() => new() { IsDark = true };

        public IPortableDialogView Create(object? owner)
        {
            Owner = owner;
            return view;
        }
    }

    private static int Show(View view, PortableMessageBoxPage page)
    {
        CultureInfo culture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            WpfPortableDialogService.EnsureRegistered();
            return PortableWpfServiceRegistry.DialogService!.ShowMessageBox(page, view);
        }
        finally
        {
            CultureInfo.CurrentUICulture = culture;
        }
    }

    private sealed class View(Action<IPortableDialogContent> run) : IPortableDialogView
    {
        private IPortableDialogContent _dialog = null!;
        private IReadOnlyList<PortableDialogNode>? _first;

        public PortableTextFont Font { get; } = LoadFont();
        public List<string> Calls { get; } = [];
        public IReadOnlyList<PortableDialogNode> First => _first!;
        public PortableSize Size { get; private set; }
        public string Copied { get; private set; } = string.Empty;
        public PortableSize MaximumSize => new(1000, 700);

        public IReadOnlyList<PortableTextFont> GetFonts(string text) => [Font];

        public void Attach(IPortableDialogContent content)
        {
            _dialog = content;
            Calls.Add("attach");
        }

        public void Update(string caption, PortableSize size, bool canClose)
        {
            Size = size;
            Calls.Add($"update {caption} {canClose}");
        }

        public void Invalidate(IReadOnlyList<PortableDialogNode> nodes) => _first ??= nodes;

        public void RunModal()
        {
            Calls.Add("run");
            run(_dialog);
        }

        public void Close() => Calls.Add("close");

        public bool SetClipboardText(string text)
        {
            Copied = text;
            return true;
        }

        private static PortableTextFont LoadFont()
        {
            byte[] data = Composition.WpfPortableTextFormattingTests.ReadArabicFont(); // has Latin letters as well
            return new PortableTextFont(data, 0, new TtfFont(data).UnitsPerEm);
        }
    }

    private sealed class Canvas : IPortableDialogCanvas
    {
        public List<PortableDialogGlyphs> Glyphs { get; } = [];
        public int Clips { get; private set; }
        public int Shapes { get; private set; }

        public void DrawRectangle(Vector4? fill, PortableDialogPen? pen, PortableRect rect, double radius) { }
        public void DrawEllipse(Vector4? fill, PortableDialogPen? pen, PortablePoint center, double radiusX, double radiusY) => Shapes++;
        public void DrawPath(Vector4? fill, PortableDialogPen? pen, PortableGeometryPath path) => Shapes++;
        public void DrawGlyphs(PortableDialogGlyphs glyphs) => Glyphs.Add(glyphs);
        public void PushClip(PortableRect rect) => Clips++;
        public void PopClip() => Clips--;
    }
}
