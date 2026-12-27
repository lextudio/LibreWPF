using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using OpenAvalon.Dialogs;
using OpenAvalon.Dialogs.Hosting;
using ProGPU.Scene;
using ProGPU.Text;
using ProGPU.Wpf.Interop;
using V = global::ProGPU.Vector;

namespace System.Windows.Media.ProGPU;

/// <summary>
/// Message boxes of WPF, and the pages that a program shows itself, with OpenAvalon.Dialogs, which has their contents and
/// behavior. The window, the modal loop and the drawing belong to WPF: what the dialog paints is handed over as a few
/// operations that WPF can draw, whatever renderer it has.
/// </summary>
internal sealed class WpfPortableDialogService : IPortableDialogService, IDialogPresenter
{
    private static readonly WpfPortableDialogService s_default = new();
    private static readonly ConditionalWeakTable<PortableTextFont, TtfFont> s_fonts = new();
    // The way back, for the font of a glyph run.
    private static readonly ConditionalWeakTable<TtfFont, PortableTextFont> s_sources = new();

    internal static void EnsureRegistered()
    {
        PortableWpfServiceRegistry.EnsureDialogService(s_default);
        DialogPresenters.Register(s_default);
    }

    public bool IsOwner(object owner) => PortableWpfServiceRegistry.DialogViews?.IsOwner(owner) == true;

    public bool HasActiveWindow => PortableWpfServiceRegistry.DialogViews?.HasActiveWindow == true;

    public DialogButton? ShowModal(DialogPage page, object? owner, Action<DialogSession> opening)
    {
        IPortableDialogViewFactory views = PortableWpfServiceRegistry.DialogViews
            ?? throw new InvalidOperationException("WPF has not been started.");
        return Show(page, views.Create(owner), views.GetLook(), opening);
    }

    public int ShowMessageBox(PortableMessageBoxPage page, IPortableDialogView view)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(view);
        DialogPage dialog = MessageBoxPage.Create(
            page.Text,
            page.Caption,
            (MessageBoxButtonSet)page.Buttons,
            page.Icon switch
            {
                16 => DialogIcon.Error,
                32 => DialogIcon.Question,
                48 => DialogIcon.Warning,
                64 => DialogIcon.Information,
                _ => DialogIcon.None,
            },
            page.DefaultButton,
            showHelp: false,
            page.RightToLeft,
            page.RightAlign);
        DialogButton? answer = Show(dialog, view, page.Look, opening: null);
        return answer is null ? -1 : dialog.Buttons.IndexOf(answer);
    }

    private static DialogButton? Show(DialogPage page, IPortableDialogView view, PortableDialogLook look, Action<DialogSession>? opening)
    {
        DialogStrings strings = DialogStrings.ForCulture(CultureInfo.CurrentUICulture);
        TtfFont font = GetFont(view.GetFonts("x")[0]);
        AddFallbackFonts(view, font, GetTexts(page, strings));
        var host = new Host(view, font, strings);
        return Dialog.ShowModal(host, page, CreateTheme(look, font), null, strings, session =>
        {
            host.Attach(session);
            opening?.Invoke(session);
        });
    }

    private static DialogTheme CreateTheme(PortableDialogLook look, TtfFont font)
    {
        DialogTheme theme = look.HighContrast is { } colors
            ? DialogTheme.CreateHighContrast(
                font, colors.Window, colors.Text, colors.Highlight, colors.HighlightText, colors.DisabledText, colors.Link)
            : look.IsDark ? DialogTheme.CreateDark(font) : DialogTheme.CreateLight(font);
        return theme with { FontSize = (float)look.FontSize };
    }

    /// <summary>
    /// On a phone and in a browser the text layout does not know the fonts of the application, so those for characters that
    /// it cannot show are made known to it.
    /// </summary>
    /// <returns>True if a font was added: texts that have been laid out may look different now.</returns>
    private static bool AddFallbackFonts(IPortableDialogView view, TtfFont font, string text)
    {
        string missing = string.Concat(text.EnumerateRunes()
            .Where(rune => !Rune.IsControl(rune) && !Rune.IsWhiteSpace(rune) && font.GetGlyphIndex((uint)rune.Value) == 0)
            .Distinct());
        if (missing.Length == 0 || !new TextLayout(missing, font, 12).Glyphs.Any(static glyph => glyph.GlyphIndex == 0)) return false;
        bool added = false;
        foreach (PortableTextFont other in view.GetFonts(missing))
        {
            TtfFont fallback = GetFont(other);
            if (ReferenceEquals(fallback, font) || !s_registered.TryAdd(fallback, fallback)) continue;
            FontManager.Default.RegisterFont(fallback, isFallback: true);
            added = true;
        }
        return added;
    }

    private static string GetTexts(DialogPage page, DialogStrings strings)
    {
        IEnumerable<string?> texts =
        [
            page.Heading, page.Text, page.Verification?.Text, page.Footnote?.Text,
            .. page.RadioButtons.Select(static button => button.Text),
            .. page.Buttons.SelectMany(button => new[]
            {
                button.Command == DialogCommand.Custom ? button.Text : strings.GetCommandText(button.Command), button.Description,
            }),
        ];
        if (page.Expander is { } expander)
        {
            texts = [.. texts, expander.Text, expander.ExpandedButtonText, expander.CollapsedButtonText,
                strings.ShowDetails, strings.HideDetails];
        }
        return string.Concat(texts);
    }

    private static readonly ConditionalWeakTable<TtfFont, TtfFont> s_registered = new();

    private static TtfFont GetFont(PortableTextFont source) => s_fonts.GetValue(source, static source =>
    {
        var font = new TtfFont(source.Data, checked((int)source.FaceIndex));
        s_sources.Add(font, source);
        return font;
    });

    private static Vector2 ToVector(PortablePoint point) => new((float)point.X, (float)point.Y);

    private static Vector2 ToVector(PortableSize size) => new((float)size.Width, (float)size.Height);

    private sealed class Host(IPortableDialogView view, TtfFont font, DialogStrings strings) : IDialogHost, IDialogWindow, IPortableDialogContent
    {
        private IDialogWindowEvents _events = null!;

        private DialogSession Session => _events.Session;

        /// <summary>The window closes itself as soon as there is an answer.</summary>
        internal void Attach(DialogSession session)
        {
            session.Closed += (_, _) => view.Close();
            view.Attach(this);
        }

        public Vector2 MaximumSize => ToVector(view.MaximumSize);

        public IDialogWindow Create(object? owner, IDialogWindowEvents events)
        {
            _events = events;
            return this;
        }

        public void Update(DialogWindowRequest request)
        {
            // A program can change the texts, or show another page.
            if (AddFallbackFonts(view, font, GetTexts(Session.Page, strings))) Session.Theme = Session.Theme with { }; // comes back here
            else view.Update(request.Caption, new PortableSize(request.Size.X, request.Size.Y), request.CanClose);
        }

        // Dialog publishes the parts together with each change; both arrive there at once.
        public void Invalidate()
        {
        }

        public void PublishAccessibility(IDialogWindow window, IReadOnlyList<DialogSemanticNode> nodes) =>
            view.Invalidate([.. nodes.Select(static node => new PortableDialogNode(
                node.Id,
                node.Role switch
                {
                    DialogRole.Text => PortableDialogNodeKind.Text,
                    DialogRole.Heading => PortableDialogNodeKind.Heading,
                    _ => PortableDialogNodeKind.Button,
                },
                node.Name,
                ToRect(node.Bounds),
                node.State.HasFlag(DialogSemanticState.Enabled),
                node.State.HasFlag(DialogSemanticState.Focused)))]);

        public void RunModal(IDialogWindow window, Func<bool> isOpen)
        {
            if (isOpen()) view.RunModal();
        }

        public void Close() => view.Close();

        public bool SetClipboardText(string text) => view.SetClipboardText(text);

        // WPF's own message box has never made a sound here.
        public void Beep(DialogIconKind icon)
        {
        }

        public void SetMaximumSize(PortableSize size) => Session.MaximumSize = ToVector(size);

        // The keys and the modifiers have the same names and numbers.
        public bool KeyDown(PortableDialogKey key, PortableDialogModifiers modifiers, bool isRepeat) =>
            Session.KeyDown((DialogKey)key, (DialogModifiers)modifiers, isRepeat);

        public void KeyUp(PortableDialogKey key) => Session.KeyUp((DialogKey)key);

        public bool CharacterDown(char character, PortableDialogModifiers modifiers, bool isRepeat) =>
            Session.CharacterDown(character, (DialogModifiers)modifiers, isRepeat);

        public void PointerDown(PortablePoint point, bool isTouch) => Session.PointerDown(ToVector(point), isTouch);

        public void PointerMove(PortablePoint point) => Session.PointerMove(ToVector(point));

        public void PointerUp(PortablePoint point) => Session.PointerUp(ToVector(point));

        public void PointerLeave() => Session.PointerLeave();

        public bool Wheel(double steps) => Session.Wheel((float)steps);

        public void CancelInput() => Session.CancelInput();

        public void Copy() => _events.Copy();

        public bool Closing() => !Session.IsOpen || _events.Closing();

        public void Closed() => _events.Closed();

        public bool Invoke(int nodeId) => Session.Invoke(nodeId);

        public bool SetFocus(int nodeId) => Session.SetFocus(nodeId);

        public void Draw(IPortableDialogCanvas canvas)
        {
            var painting = new global::ProGPU.Scene.DrawingContext();
            _events.Draw(painting);
            foreach (RenderCommand command in painting.Commands) Replay(canvas, command);
        }
    }

    private static void Replay(IPortableDialogCanvas canvas, in RenderCommand command)
    {
        Vector4? fill = command.Brush is null ? null : GetColor(command.Brush);
        PortableDialogPen? pen = command.Pen is not { } source ? null : new PortableDialogPen(
            GetColor(source.Brush), source.Thickness, source.StartLineCap == V.PenLineCap.Round, source.LineJoin == V.PenLineJoin.Round);
        switch (command.Type)
        {
            case RenderCommandType.DrawRect:
                canvas.DrawRectangle(fill, pen, ToRect(command.Rect), 0);
                break;
            case RenderCommandType.DrawRoundedRect:
                canvas.DrawRectangle(fill, pen, ToRect(command.Rect), command.RadiusX);
                break;
            case RenderCommandType.DrawEllipse:
                canvas.DrawEllipse(fill, pen, ToPoint(command.Position2), command.RadiusX, command.RadiusY);
                break;
            case RenderCommandType.DrawLine:
                canvas.DrawPath(null, pen, new PortableGeometryPath
                {
                    Figures = [new PortablePathFigure
                    {
                        StartPoint = ToPoint(command.Position),
                        IsFilled = false,
                        Segments = [PortablePathSegment.Line(ToPoint(command.Position2), false, true)],
                    }],
                });
                break;
            case RenderCommandType.DrawPath:
                canvas.DrawPath(fill, pen, ToPath(command.Path!));
                break;
            case RenderCommandType.DrawGlyphRun:
                TtfFont font = command.Font!;
                canvas.DrawGlyphs(new PortableDialogGlyphs(
                    command.GlyphIndices!, command.GlyphPositions!, ToPoint(command.Position), command.FontSize, fill!.Value)
                {
                    NativeFont = font,
                    Font = s_sources.TryGetValue(font, out PortableTextFont? known) ? known : null,
                    FontPath = font.FilePath,
                    FaceIndex = font.FaceIndex,
                });
                break;
            case RenderCommandType.PushClip:
                canvas.PushClip(ToRect(command.Rect));
                break;
            case RenderCommandType.PopClip:
                canvas.PopClip();
                break;
            default:
                throw new NotSupportedException($"A dialog is not drawn with {command.Type}.");
        }
    }

    private static Vector4 GetColor(V.Brush brush) => brush is V.SolidColorBrush solid
        ? solid.Color with { W = solid.Color.W * solid.Opacity }
        : throw new NotSupportedException("A dialog is drawn with plain colors.");

    private static PortableGeometryPath ToPath(V.PathGeometry path) => new()
    {
        Figures = [.. path.Figures.Select(static figure => new PortablePathFigure
        {
            StartPoint = ToPoint(figure.StartPoint),
            IsClosed = figure.IsClosed,
            IsFilled = figure.IsFilled,
            Segments = [.. figure.Segments.Select(static segment => segment switch
            {
                V.LineSegment line => PortablePathSegment.Line(ToPoint(line.Point), false, true),
                V.CubicBezierSegment curve => PortablePathSegment.CubicBezier(
                    ToPoint(curve.ControlPoint1), ToPoint(curve.ControlPoint2), ToPoint(curve.Point), false, true),
                _ => throw new NotSupportedException("A dialog is drawn with lines and cubic curves."),
            })],
        })],
    };

    private static PortablePoint ToPoint(Vector2 point) => new(point.X, point.Y);

    private static PortableRect ToRect(global::ProGPU.Scene.Rect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);
}
