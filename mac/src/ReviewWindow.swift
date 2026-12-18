import AppKit

/// Janela de revisão (igual à do Windows): o texto final em letra grande, para editar livremente.
/// Não marca erros automaticamente. "Revisar com IA" pede uma revisão mais livre; "Desfazer revisão"
/// volta ao texto anterior. ⌘Enter insere; Esc cancela.
final class ReviewWindowController: NSObject, NSTextViewDelegate {
    private var fontSize: CGFloat
    private var result: String?
    private let originalText: String
    private let whisperText: String?
    private var beforeRevision: String?

    private let window: NSPanel
    private let textView: NSTextView
    private let infoLabel = NSTextField(labelWithString: "")
    private let statusLabel = NSTextField(wrappingLabelWithString: "")
    private let reviseButton = NSButton(title: "✨ Revisar com IA", target: nil, action: nil)
    private let undoButton = NSButton(title: "↶ Desfazer revisão", target: nil, action: nil)

    /// Mostra a janela (modal) e devolve o texto a inserir, ou nil se a pessoa cancelou.
    @MainActor
    static func run(text: String, whisperText: String?) -> String? {
        let c = ReviewWindowController(text: text, whisperText: whisperText)
        return c.runModal()
    }

    private init(text: String, whisperText: String?) {
        self.originalText = text
        self.whisperText = whisperText
        fontSize = CGFloat(min(36, max(11, SettingsService.current.reviewFontSize)))
        window = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 1000, height: 640),
                         styleMask: [.titled, .closable, .resizable], backing: .buffered, defer: false)
        window.title = "Revisão de alta precisão — VoxIA"
        window.level = .floating
        window.minSize = NSSize(width: 760, height: 460)

        let scroll = NSTextView.scrollableTextView()
        textView = scroll.documentView as! NSTextView
        super.init()

        textView.isRichText = false
        textView.allowsUndo = true
        textView.isAutomaticQuoteSubstitutionEnabled = false
        textView.isAutomaticDashSubstitutionEnabled = false
        textView.isAutomaticSpellingCorrectionEnabled = false
        textView.textContainerInset = NSSize(width: 18, height: 18)
        textView.font = NSFont.systemFont(ofSize: fontSize)
        textView.string = text
        textView.delegate = self

        let help = NSTextField(wrappingLabelWithString: "Corrija direto no texto ou use Revisar com IA  ·  ⌘Enter: inserir  ·  Esc: cancelar")
        help.textColor = .secondaryLabelColor

        // Painel lateral
        let title = NSTextField(labelWithString: "Revisão por IA")
        title.font = NSFont.boldSystemFont(ofSize: 14)
        let tip = NSTextField(wrappingLabelWithString: "A IA relê o texto com mais liberdade: corrige palavras mal entendidas, melhora a redação e segue as instruções do perfil, sem inventar nada.")
        tip.textColor = .secondaryLabelColor
        tip.preferredMaxLayoutWidth = 280
        statusLabel.textColor = .secondaryLabelColor
        statusLabel.preferredMaxLayoutWidth = 280
        reviseButton.target = self
        reviseButton.action = #selector(reviseTapped)
        reviseButton.bezelColor = .controlAccentColor
        undoButton.target = self
        undoButton.action = #selector(undoTapped)
        undoButton.isHidden = true

        let side = NSStackView(views: [title, tip, reviseButton, undoButton, statusLabel])
        side.orientation = .vertical
        side.alignment = .leading
        side.spacing = 10
        side.edgeInsets = NSEdgeInsets(top: 14, left: 14, bottom: 14, right: 14)
        for v in [reviseButton, undoButton] as [NSView] {
            v.widthAnchor.constraint(equalToConstant: 250).isActive = true
        }
        side.widthAnchor.constraint(equalToConstant: 310).isActive = true

        // Rodapé
        let smaller = NSButton(title: "A−", target: self, action: #selector(smallerTapped))
        let bigger = NSButton(title: "A+", target: self, action: #selector(biggerTapped))
        let cancel = NSButton(title: "Cancelar (Esc)", target: self, action: #selector(cancelTapped))
        let insert = NSButton(title: "Inserir (⌘Enter)", target: self, action: #selector(insertTapped))
        insert.bezelColor = .controlAccentColor
        let spacer = NSView()
        spacer.setContentHuggingPriority(.defaultLow, for: .horizontal)
        let footer = NSStackView(views: [infoLabel, smaller, bigger, spacer, cancel, insert])
        footer.orientation = .horizontal
        footer.edgeInsets = NSEdgeInsets(top: 10, left: 18, bottom: 12, right: 18)

        let middle = NSStackView(views: [scroll, side])
        middle.orientation = .horizontal
        middle.alignment = .top
        middle.distribution = .fill
        scroll.setContentHuggingPriority(.defaultLow, for: .horizontal)
        scroll.heightAnchor.constraint(equalTo: middle.heightAnchor).isActive = true

        let root = NSStackView(views: [help, middle, footer])
        root.orientation = .vertical
        root.alignment = .leading
        root.spacing = 6
        root.edgeInsets = NSEdgeInsets(top: 12, left: 0, bottom: 0, right: 0)
        help.leadingAnchor.constraint(equalTo: root.leadingAnchor, constant: 18).isActive = true
        middle.widthAnchor.constraint(equalTo: root.widthAnchor).isActive = true
        footer.widthAnchor.constraint(equalTo: root.widthAnchor).isActive = true
        middle.setContentHuggingPriority(.defaultLow, for: .vertical)
        window.contentView = root

        updateInfo()
    }

    @MainActor
    private func runModal() -> String? {
        window.center()
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
        window.makeFirstResponder(textView)

        let monitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            guard let self = self, event.window === self.window else { return event }
            let mods = event.modifierFlags.intersection(.deviceIndependentFlagsMask)
            switch event.keyCode {
            case 36 where mods.contains(.command) || mods.contains(.control),
                 76 where mods.contains(.command) || mods.contains(.control):  // Enter
                self.insertTapped(); return nil
            case 53:  // Esc
                self.cancelTapped(); return nil
            default:
                return event
            }
        }
        NSApp.runModal(for: window)
        if let monitor = monitor { NSEvent.removeMonitor(monitor) }
        window.orderOut(nil)
        return result
    }

    // MARK: - Ações

    @objc private func insertTapped() {
        result = textView.string
        NSApp.stopModal()
    }

    @objc private func cancelTapped() {
        result = nil
        NSApp.stopModal()
    }

    @objc private func smallerTapped() { changeFont(-2) }
    @objc private func biggerTapped() { changeFont(2) }

    private func changeFont(_ delta: CGFloat) {
        fontSize = min(36, max(11, fontSize + delta))
        textView.font = NSFont.systemFont(ofSize: fontSize)
        SettingsService.current.reviewFontSize = Double(fontSize)
        SettingsService.save()
    }

    @objc private func reviseTapped() {
        let current = textView.string
        guard !current.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return }
        reviseButton.isEnabled = false
        reviseButton.title = "Revisando..."
        statusLabel.stringValue = "A IA está revisando o texto. Aguarde alguns segundos."
        let whisper = whisperText
        Task { [weak self] in
            let revised = await TextCorrectionService.revise(currentText: current, whisperText: whisper)
            await MainActor.run { self?.applyRevision(revised) }
        }
    }

    private func applyRevision(_ revised: String?) {
        reviseButton.isEnabled = true
        reviseButton.title = "✨ Revisar com IA"
        guard let revised = revised, !revised.isEmpty else {
            statusLabel.stringValue = "Não foi possível revisar agora (internet ou limite da Groq). O texto não foi alterado."
            return
        }
        beforeRevision = textView.string
        textView.string = revised
        textView.setSelectedRange(NSRange(location: (revised as NSString).length, length: 0))
        undoButton.isHidden = false
        statusLabel.stringValue = "Texto revisado. Confira e, se não gostar, clique em Desfazer."
        updateInfo()
    }

    @objc private func undoTapped() {
        guard let before = beforeRevision else { return }
        textView.string = before
        beforeRevision = nil
        undoButton.isHidden = true
        statusLabel.stringValue = "Revisão desfeita."
        updateInfo()
    }

    // MARK: - Texto

    func textDidChange(_ notification: Notification) {
        updateInfo()
    }

    private func updateInfo() {
        infoLabel.stringValue = textView.string == originalText ? "Texto sem alterações." : "Texto editado."
    }
}
