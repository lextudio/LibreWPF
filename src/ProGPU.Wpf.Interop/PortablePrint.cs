namespace ProGPU.Wpf.Interop;

/// <summary>A document for the platform's print dialog. Sizes are in points (1/72 inch).</summary>
/// <param name="JobName">What the print queue shows.</param>
/// <param name="Pdf">The whole document.</param>
/// <param name="PageWidth">The width of the first page; the platform chooses paper of that size.</param>
/// <param name="IsGrayscale">The application asked for a print without colour.</param>
public sealed record PortablePrintDocument(
    string JobName, byte[] Pdf, int PageCount, double PageWidth, double PageHeight, bool IsGrayscale);

/// <summary>
/// Printing where the platform offers no print queues, only a dialog of its own that previews a finished document and lets the
/// user choose printer, pages and copies (iOS, Android). WPF's <c>PrintDialog</c> then shows nothing itself: its
/// <c>ShowDialog</c> returns true, and the document that the application prints goes to this service.
/// </summary>
public interface IPortablePrintService
{
    /// <summary>The device can print at all; if not, <c>PrintDialog.ShowDialog</c> returns false.</summary>
    bool IsAvailable { get; }

    /// <summary>Shows the dialog for a document and returns at once. Whether the user prints it is not reported.</summary>
    void Print(PortablePrintDocument document);
}

public static partial class PortableWpfServiceRegistry
{
    /// <summary>Set by a host before the application starts.</summary>
    public static IPortablePrintService? PrintService { get; set; }
}
