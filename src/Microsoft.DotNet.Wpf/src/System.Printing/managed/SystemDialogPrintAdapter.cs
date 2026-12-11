using System.Globalization;
using PrintingTools.Core;
using ProGPU.Wpf.Interop;

namespace System.Printing;

/// <summary>
/// The print system of a platform that has only a print dialog of its own (iOS, Android): one default queue that stands for
/// whatever printer the user chooses there. It offers common paper sizes, for the application to lay out its pages; copies,
/// pages and the printer itself are chosen in that dialog.
/// </summary>
internal sealed class SystemDialogPrintAdapter : IPrintAdapter
{
    private static readonly PrinterInfo s_printer = new(new PrinterId("system-dialog"), "System print dialog", isDefault: true);

    // Where Letter is the usual paper.
    private static readonly HashSet<string> s_letterRegions =
        new(StringComparer.OrdinalIgnoreCase) { "US", "CA", "MX", "PR", "PH", "CL", "CO", "CR", "GT", "NI", "PA", "SV", "VE", "DO" };

    private readonly IPortablePrintService _service;

    internal SystemDialogPrintAdapter(IPortablePrintService service) => _service = service;

    internal static PrintingTools.Core.PrintCapabilities GetCapabilities(string region)
    {
        PrintingTools.Core.PageMediaSize[] sizes =
        [
            CommonPageMediaSizes.A4, CommonPageMediaSizes.Letter, CommonPageMediaSizes.Legal,
            new("A5", 420d, 595d), new("A3", 842d, 1191d), CommonPageMediaSizes.Tabloid,
        ];
        var standard = s_letterRegions.Contains(region) ? CommonPageMediaSizes.Letter : CommonPageMediaSizes.A4;
        return new PrintingTools.Core.PrintCapabilities(
            Array.ConvertAll(sizes, size => new PageMediaSizeInfo(size, isDefault: size.Equals(standard))),
            [PrintingTools.Core.PageOrientation.Portrait, PrintingTools.Core.PageOrientation.Landscape],
            DuplexingSupport.None,
            [ColorMode.Color, ColorMode.Monochrome],
            [1]);
    }

    internal void Print(string jobName, byte[] pdf, int pageCount, double pageWidth, double pageHeight, PrintTicketModel ticket) =>
        _service.Print(new PortablePrintDocument(jobName, pdf, pageCount, pageWidth, pageHeight, ticket.ColorMode == ColorMode.Monochrome));

    public Task<IReadOnlyList<PrinterInfo>> GetPrintersAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PrinterInfo>>(_service.IsAvailable ? [s_printer] : []);

    public Task<PrintingTools.Core.PrintCapabilities> GetCapabilitiesAsync(
        PrinterId printerId, PrintTicketModel? baseTicket = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(GetCapabilities(RegionInfo.CurrentRegion.TwoLetterISORegionName));

    public Task<PrintSession> CreateSessionAsync(PrintRequest request, CancellationToken cancellationToken = default) => throw NoSessions();

    public Task PrintAsync(PrintSession session, CancellationToken cancellationToken = default) => throw NoSessions();

    public Task<PrintPreviewModel> CreatePreviewAsync(PrintSession session, CancellationToken cancellationToken = default) => throw NoSessions();

    private static PlatformNotSupportedException NoSessions() => new("The platform's print dialog takes finished documents only.");
}
