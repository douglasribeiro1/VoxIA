import AppKit

/// Diz se a voz está sendo captada bem (mesma regra do Windows e do Android). Recebe o volume (RMS)
/// do microfone cerca de 20 vezes por segundo.
final class MicQualityMonitor {
    enum Quality { case starting, noSignal, silence, low, good, tooLoud }

    private static let noiseFloor: Double = 25
    private static let fullScale: Double = 9000
    private static let deadRms: Float = 4
    private static let lowRms: Float = 180
    private static let goodRms: Float = 600

    private var window: [Float] = []   // últimos ~2 s de volume
    private var count = 0
    private var maxEver: Float = 0

    func reset() {
        window = []
        count = 0
        maxEver = 0
    }

    /// Volume em escala logarítmica (como o ouvido percebe), de 0 a 1.
    func levelOf(_ rms: Float) -> Float {
        if Double(rms) <= Self.noiseFloor { return 0 }
        let v = log10(Double(rms) / Self.noiseFloor) / log10(Self.fullScale / Self.noiseFloor)
        return Float(min(1, max(0, v)))
    }

    func push(rms: Float, clipped: Bool) -> Quality {
        count += 1
        if rms > maxEver { maxEver = rms }
        window.append(rms)
        if window.count > 40 { window.removeFirst() }
        return evaluate(clipped: clipped)
    }

    private func evaluate(clipped: Bool) -> Quality {
        if count < 12 { return .starting }
        if maxEver <= Self.deadRms && count >= 40 { return .noSignal }
        if clipped { return .tooLoud }
        let recentMax = window.max() ?? 0
        if recentMax >= Self.goodRms { return .good }
        if recentMax >= Self.lowRms { return .low }
        if maxEver < Self.lowRms && count >= 60 { return .noSignal }
        return .silence
    }

    static func text(_ q: Quality) -> String {
        switch q {
        case .good: return "Captando bem"
        case .low: return "Fale mais alto"
        case .tooLoud: return "Alto demais"
        case .noSignal: return "SEM SOM no microfone!"
        case .silence: return "Silêncio"
        case .starting: return "Gravando..."
        }
    }

    static func color(_ q: Quality) -> NSColor {
        switch q {
        case .good: return NSColor(calibratedRed: 74 / 255, green: 222 / 255, blue: 128 / 255, alpha: 1)
        case .low, .tooLoud: return NSColor(calibratedRed: 251 / 255, green: 191 / 255, blue: 36 / 255, alpha: 1)
        case .noSignal: return NSColor(calibratedRed: 248 / 255, green: 113 / 255, blue: 113 / 255, alpha: 1)
        case .silence, .starting: return NSColor(calibratedRed: 203 / 255, green: 213 / 255, blue: 225 / 255, alpha: 1)
        }
    }
}
