import XCTest
import XCUIAutomation

/// Runs Apple's XCUITest accessibility audit against the Showcase bundle and keeps only
/// findings on the published WPF nodes (identifiers `ax*`). AppKit chrome and issues outside
/// that tree belong to the host, not to the WPF export.
final class AccessibilityAuditTests: XCTestCase {
    func testShowcaseAccessibilityAudit() throws {
        // Scheme environment variables are not reliably propagated to the UI-test
        // runner on every Xcode version, so the driver also writes a per-user marker.
        let marker = URL(fileURLWithPath: NSHomeDirectory())
            .appendingPathComponent("Library/Caches/ProGPU.ShowcaseUITests/app-path")
        let environmentPath = ProcessInfo.processInfo.environment["SHOWCASE_APP"] ?? ""
        let markerPath = (try? String(contentsOf: marker, encoding: .utf8))?
            .trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        let path = environmentPath.isEmpty ? markerPath : environmentPath
        guard !path.isEmpty else {
            throw NSError(
                domain: "ShowcaseUITests",
                code: 1,
                userInfo: [NSLocalizedDescriptionKey:
                    "SHOWCASE_APP is not set and \(marker.path) is missing"])
        }

        let app = XCUIApplication(url: URL(fileURLWithPath: path))
        app.launch()
        defer { app.terminate() }

        // A green audit is meaningless if the WPF export is absent: require at least one
        // published ax* node before trusting the audit's filtered result.
        let published = app.descendants(matching: .any)
            .matching(NSPredicate(format: "identifier BEGINSWITH %@", "ax"))
        let publishedCount = published.count
        print("PUBLISHED ax nodes=\(publishedCount)")
        if publishedCount == 0 {
            throw NSError(
                domain: "ShowcaseUITests",
                code: 3,
                userInfo: [NSLocalizedDescriptionKey:
                    "the application exposes no ax* accessibility nodes"])
        }

        try app.performAccessibilityAudit(
            for: [.elementDetection, .hitRegion, .sufficientElementDescription, .action, .parentChild]
        ) { issue in
            guard let element = issue.element else {
                // Host/chrome-level finding without an element is out of the ax-only scope.
                print("AUDIT type=\(issue.auditType.rawValue) id=<nil> :: \(issue.compactDescription)")
                return true
            }
            let identifier = element.identifier
            print("AUDIT type=\(issue.auditType.rawValue) id=\(identifier) :: \(issue.compactDescription)")
            print("AUDIT-DETAIL id=\(identifier) :: \(issue.detailedDescription)")
            return !identifier.hasPrefix("ax")
        }
    }
}
