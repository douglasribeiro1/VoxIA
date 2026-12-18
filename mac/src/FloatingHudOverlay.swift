import Foundation
import AppKit

/// Indicador flutuante no canto inferior direito, igual ao do Windows. Gravando: uma cápsula com bolinha
/// colorida, o aviso de qualidade da captação e a onda do volume real do microfone. Nos outros estados,
/// um botão redondo com ícone.
public class FloatingHudOverlay: NSPanel {
    /// Volume bruto (RMS) do microfone e se houve saturação recente; quem grava informa.
    public var levelProvider: (() -> (Float, Bool))?

    private let content = HudContentView(frame: NSRect(x: 0, y: 0, width: 46, height: 46))
    private let meter = MicQualityMonitor()
    private var levels = [CGFloat](repeating: 0, count: 18)
    private var hideTimer: Timer?
    private var meterTimer: Timer?

    public init() {
        super.init(contentRect: NSRect(x: 0, y: 0, width: 46, height: 46),
                   styleMask: [.borderless, .nonactivatingPanel],
                   backing: .buffered,
                   defer: false)
        self.isFloatingPanel = true
        self.level = .floating
        self.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        self.backgroundColor = .clear
        self.isOpaque = false
        self.hasShadow = true
        self.contentView = content
    }

    public func showRecording() {
        DispatchQueue.main.async {
            self.hideTimer?.invalidate()
            self.meter.reset()
            self.levels = [CGFloat](repeating: 0, count: self.levels.count)
            self.content.mode = .recording
            self.content.label = MicQualityMonitor.text(.starting)
            self.content.accent = MicQualityMonitor.color(.starting)
            self.content.noSignalBlink = false
            self.showPanel(width: 250, height: 34)
            self.startMeter()
        }
    }

    public func showProcessing() {
        DispatchQueue.main.async {
            self.showGlyph("⏳", color: NSColor(red: 1.0, green: 0.75, blue: 0.0, alpha: 1), hideAfter: nil)
        }
    }

    public func showSuccess() {
        DispatchQueue.main.async {
            self.showGlyph("✓", color: NSColor(red: 0.15, green: 0.75, blue: 0.3, alpha: 1), hideAfter: 1.5)
        }
    }

    public func showError(_ msg: String) {
        DispatchQueue.main.async {
            self.showGlyph("⚠", color: NSColor(red: 0.9, green: 0.2, blue: 0.2, alpha: 1), hideAfter: 2.0)
        }
    }

    private func showGlyph(_ glyph: String, color: NSColor, hideAfter: TimeInterval?) {
        stopMeter()
        hideTimer?.invalidate()
        content.mode = .glyph
        content.glyph = glyph
        content.accent = color
        showPanel(width: 46, height: 46)
        if let t = hideAfter {
            hideTimer = Timer.scheduledTimer(withTimeInterval: t, repeats: false) { [weak self] _ in
                self?.orderOut(nil)
            }
        }
    }

    private func showPanel(width: CGFloat, height: CGFloat) {
        setContentSize(NSSize(width: width, height: height))
        content.frame = NSRect(x: 0, y: 0, width: width, height: height)
        positionBottomRight()
        orderFront(nil)
    }

    private func startMeter() {
        meterTimer?.invalidate()
        meterTimer = Timer.scheduledTimer(withTimeInterval: 0.05, repeats: true) { [weak self] _ in
            self?.tickMeter()
        }
    }

    private func stopMeter() {
        meterTimer?.invalidate()
        meterTimer = nil
    }

    private func tickMeter() {
        let (rms, clipped) = levelProvider?() ?? (0, false)
        levels.removeFirst()
        levels.append(CGFloat(meter.levelOf(rms)))
        let quality = meter.push(rms: rms, clipped: clipped)
        content.levels = levels
        content.label = MicQualityMonitor.text(quality)
        content.accent = MicQualityMonitor.color(quality)
        content.noSignalBlink = (quality == .noSignal)
        content.needsDisplay = true
    }

    private func positionBottomRight() {
        if let screen = NSScreen.main {
            let visibleFrame = screen.visibleFrame
            let width = frame.width
            let x = visibleFrame.maxX - max(65, width + 20)
            let y = visibleFrame.minY + 25
            self.setFrameOrigin(NSPoint(x: x, y: y))
        }
    }
}

/// Desenho do indicador: cápsula de gravação ou botão redondo com ícone.
final class HudContentView: NSView {
    enum Mode { case recording, glyph }

    var mode: Mode = .glyph
    var label = ""
    var glyph = ""
    var accent = NSColor.white
    var levels: [CGFloat] = []
    var noSignalBlink = false

    override func draw(_ dirtyRect: NSRect) {
        let w = bounds.width
        let h = bounds.height
        switch mode {
        case .recording:
            NSColor(calibratedRed: 14 / 255, green: 15 / 255, blue: 18 / 255, alpha: 0.94).setFill()
            NSBezierPath(roundedRect: bounds, xRadius: h / 2, yRadius: h / 2).fill()

            // Bolinha que pisca quando não há som
            var dotAlpha: CGFloat = 1
            if noSignalBlink && Int(Date().timeIntervalSince1970 * 2) % 2 == 1 { dotAlpha = 0.35 }
            accent.withAlphaComponent(dotAlpha).setFill()
            NSBezierPath(ovalIn: NSRect(x: 12, y: h / 2 - 5, width: 10, height: 10)).fill()

            let paragraph = NSMutableParagraphStyle()
            paragraph.lineBreakMode = .byTruncatingTail
            let attrs: [NSAttributedString.Key: Any] = [
                .font: NSFont.boldSystemFont(ofSize: 11),
                .foregroundColor: accent,
                .paragraphStyle: paragraph
            ]
            let textRect = NSRect(x: 28, y: (h - 16) / 2, width: w - 28 - 92 - 10, height: 16)
            (label as NSString).draw(in: textRect, withAttributes: attrs)

            // Onda: pontinhos no silêncio, barras altas com voz
            let waveWidth: CGFloat = 92
            let left = w - waveWidth - 14
            let count = max(1, levels.count - 1)
            let step = waveWidth / CGFloat(count)
            let maxHalf = h / 2 - 6
            for (i, level) in levels.enumerated() {
                let half = max(0.5, level * maxHalf)
                let x = left + CGFloat(i) * step
                let path = NSBezierPath()
                path.lineWidth = 3
                path.lineCapStyle = .round
                path.move(to: NSPoint(x: x, y: h / 2 - half))
                path.line(to: NSPoint(x: x, y: h / 2 + half))
                accent.withAlphaComponent(0.43 + 0.57 * CGFloat(i) / CGFloat(count)).setStroke()
                path.stroke()
            }

        case .glyph:
            let circle = NSBezierPath(ovalIn: bounds.insetBy(dx: 1.5, dy: 1.5))
            NSColor(calibratedRed: 0.08, green: 0.08, blue: 0.10, alpha: 0.95).setFill()
            circle.fill()
            accent.withAlphaComponent(0.8).setStroke()
            circle.lineWidth = 2
            circle.stroke()

            let attrs: [NSAttributedString.Key: Any] = [.font: NSFont.systemFont(ofSize: 18), .foregroundColor: accent]
            let size = (glyph as NSString).size(withAttributes: attrs)
            (glyph as NSString).draw(at: NSPoint(x: (w - size.width) / 2, y: (h - size.height) / 2), withAttributes: attrs)
        }
    }
}
