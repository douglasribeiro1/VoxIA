import AppKit

/// Revisão de alta precisão: texto final em letra grande com os trechos duvidosos realçados.
/// Cmd+Enter (ou Ctrl+Enter) insere; Esc cancela; Tab / Shift+Tab pulam entre os realces;
/// Enter no campo "Corrigir para" aplica a correção.
final class ReviewWindowController: NSObject, NSTextViewDelegate, NSTextFieldDelegate {
    private static let changedColor = NSColor(calibratedRed: 1.0, green: 0.925, blue: 0.6, alpha: 1)
    private static let doubtColor = NSColor(calibratedRed: 1.0, green: 0.77, blue: 0.77, alpha: 1)

    private var marks: [ReviewMark]
    private var current: ReviewMark?
    private var fontSize: CGFloat
    private var painting = false
    private var result: String?

    private let window: NSPanel
    private let textView: NSTextView
    private let infoLabel = NSTextField(labelWithString: "")
    private let heardLabel = NSTextField(wrappingLabelWithString: "")
    private let suggestionLabel = NSTextField(wrappingLabelWithString: "")
    private let reasonLabel = NSTextField(wrappingLabelWithString: "")
    private let fixField = NSTextField(string: "")
    private let dictCheck = NSButton(checkboxWithTitle: "Adicionar a correção ao dicionário", target: nil, action: nil)
    private var applyButton: NSButton!
    private var suggestionButton: NSButton!
    private var originalButton: NSButton!
    private var keepButton: NSButton!

    /// Mostra a janela (modal) e devolve o texto a inserir, ou nil se a pessoa cancelou.
    @MainActor
    static func run(text: String, marks: [ReviewMark]) -> String? {
        let c = ReviewWindowController(text: text, marks: marks)
        return c.runModal()
    }

    private init(text: String, marks: [ReviewMark]) {
        self.marks = marks
        fontSize = CGFloat(min(36, max(11, SettingsService.current.reviewFontSize)))
        window = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 1000, height: 640),
                         styleMask: [.titled, .closable, .resizable], backing: .buffered, defer: false)
        window.title = "Revisão de alta precisão — VoxIA"
        window.level = .floating
        window.minSize = NSSize(width: 760, height: 460)

        let scroll = NSTextView.scrollableTextView()
        textView = scroll.documentView as! NSTextView
        super.init()

        textView.isRichText = true
        textView.allowsUndo = true
        textView.isAutomaticQuoteSubstitutionEnabled = false
        textView.isAutomaticDashSubstitutionEnabled = false
        textView.isAutomaticSpellingCorrectionEnabled = false
        textView.textContainerInset = NSSize(width: 18, height: 18)
        textView.string = text
        textView.delegate = self

        let help = NSTextField(wrappingLabelWithString: "Amarelo: a IA mudou o que o Whisper ouviu  ·  Vermelho: a IA desconfia  ·  Tab: próximo realce  ·  ⌘Enter: inserir  ·  Esc: cancelar")
        help.textColor = .secondaryLabelColor

        // Painel lateral
        let title = NSTextField(labelWithString: "Trecho selecionado")
        title.font = NSFont.boldSystemFont(ofSize: 14)
        reasonLabel.textColor = .secondaryLabelColor
        for l in [heardLabel, suggestionLabel, reasonLabel] { l.preferredMaxLayoutWidth = 280 }
        fixField.font = NSFont.systemFont(ofSize: 15)
        fixField.delegate = self
        dictCheck.state = .on
        applyButton = NSButton(title: "Aplicar correção (Enter)", target: self, action: #selector(applyTapped))
        applyButton.bezelColor = .controlAccentColor
        suggestionButton = NSButton(title: "Usar sugestão da IA", target: self, action: #selector(suggestionTapped))
        originalButton = NSButton(title: "Voltar ao que o Whisper ouviu", target: self, action: #selector(originalTapped))
        keepButton = NSButton(title: "Está certo, manter", target: self, action: #selector(keepTapped))
        let side = NSStackView(views: [title, heardLabel, suggestionLabel, reasonLabel,
                                       NSTextField(labelWithString: "Corrigir para:"), fixField, dictCheck,
                                       applyButton, suggestionButton, originalButton, keepButton])
        side.orientation = .vertical
        side.alignment = .leading
        side.spacing = 8
        side.edgeInsets = NSEdgeInsets(top: 14, left: 14, bottom: 14, right: 14)
        for v in [fixField, applyButton!, suggestionButton!, originalButton!, keepButton!] as [NSView] {
            v.widthAnchor.constraint(equalToConstant: 280).isActive = true
        }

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
        side.widthAnchor.constraint(equalToConstant: 310).isActive = true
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

        repaint()
        updateInfo()
        select(marks.first)
    }

    @MainActor
    private func runModal() -> String? {
        window.center()
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
        if let m = current { focus(m) }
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
            case 48 where !self.marks.isEmpty:  // Tab
                self.step(mods.contains(.shift) ? -1 : 1); return nil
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

    @objc private func applyTapped() { apply(fixField.stringValue) }
    @objc private func suggestionTapped() { if let m = current { apply(m.suggestion) } }
    @objc private func originalTapped() { if let m = current { apply(m.original) } }

    @objc private func keepTapped() {
        guard let m = current else { return }
        if dictCheck.state == .on && m.kind == .doubt && m.text.count <= 40 {
            // O termo estava certo e a IA não o conhecia: entra como vocabulário
            DictionaryService.addOrUpdate(original: m.text, replacement: m.text, isVocabularyOnly: true)
        }
        removeCurrent()
    }

    @objc private func smallerTapped() { changeFont(-2) }
    @objc private func biggerTapped() { changeFont(2) }

    private func changeFont(_ delta: CGFloat) {
        fontSize = min(36, max(11, fontSize + delta))
        SettingsService.current.reviewFontSize = Double(fontSize)
        SettingsService.save()
        repaint()
    }

    func control(_ control: NSControl, textView: NSTextView, doCommandBy commandSelector: Selector) -> Bool {
        if control === fixField && commandSelector == #selector(NSResponder.insertNewline(_:)) {
            apply(fixField.stringValue)
            return true
        }
        return false
    }

    private func apply(_ newTextRaw: String) {
        guard let m = current else { return }
        let newText = newTextRaw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !newText.isEmpty, let storage = textView.textStorage,
              m.range.location + m.range.length <= storage.length else { return }
        let wrong = m.text
        painting = true
        storage.replaceCharacters(in: m.range, with: newText)
        painting = false
        let delta = (newText as NSString).length - m.range.length
        for o in marks where o !== m && o.range.location > m.range.location { o.range.location += delta }

        if dictCheck.state == .on {
            if wrong != newText { DictionaryService.addOrUpdate(original: wrong, replacement: newText) }
            if !m.original.isEmpty && m.original != wrong && m.original != newText && m.original.count <= 40 {
                DictionaryService.addOrUpdate(original: m.original, replacement: newText)
            }
        }
        removeCurrent()
    }

    private func removeCurrent() {
        guard let m = current, let i = marks.firstIndex(where: { $0 === m }) else { return }
        marks.remove(at: i)
        current = nil
        repaint()
        updateInfo()
        if marks.isEmpty {
            select(nil)
            window.makeFirstResponder(textView)
        } else {
            let next = marks[min(i, marks.count - 1)]
            select(next)
            focus(next)
            window.makeFirstResponder(fixField)
        }
    }

    private func step(_ dir: Int) {
        guard !marks.isEmpty else { return }
        var i = current.flatMap { c in marks.firstIndex(where: { $0 === c }) } ?? -1
        i = (i + dir + marks.count) % marks.count
        select(marks[i])
        focus(marks[i])
        window.makeFirstResponder(fixField)
    }

    private func focus(_ m: ReviewMark) {
        painting = true
        textView.setSelectedRange(m.range)
        textView.scrollRangeToVisible(m.range)
        painting = false
    }

    private func select(_ m: ReviewMark?) {
        current = m
        let has = m != nil
        for c in [fixField, applyButton!, keepButton!, dictCheck] as [NSControl] { c.isEnabled = has }
        originalButton.isEnabled = has && !(m!.original.isEmpty) && m!.original != m!.text
        suggestionButton.isEnabled = has && !(m!.suggestion.isEmpty) && m!.suggestion != m!.text
        guard let m = m else {
            heardLabel.stringValue = marks.isEmpty ? "Nenhum trecho duvidoso. Confira o texto e aperte ⌘Enter." : "Clique num trecho realçado."
            suggestionLabel.stringValue = ""
            reasonLabel.stringValue = ""
            fixField.stringValue = ""
            return
        }
        heardLabel.stringValue = "Whisper ouviu: " + (m.original.isEmpty ? "(igual ao texto)" : "\"\(m.original)\"")
        suggestionLabel.stringValue = m.suggestion.isEmpty ? "Texto atual: \"\(m.text)\"" : "Sugestão da IA: \"\(m.suggestion)\""
        reasonLabel.stringValue = m.reason
        fixField.stringValue = m.suggestion.isEmpty ? m.text : m.suggestion
        repaint()
    }

    // MARK: - Texto

    func textViewDidChangeSelection(_ notification: Notification) {
        guard !painting, NSApp.currentEvent?.type == .leftMouseUp else { return }
        let idx = textView.selectedRange().location
        if let m = marks.first(where: { idx >= $0.range.location && idx <= $0.range.location + $0.range.length }), m !== current {
            select(m)
        }
    }

    func textDidChange(_ notification: Notification) {
        guard !painting else { return }
        relocate()
        updateInfo()
    }

    /// Depois de uma edição livre, reencontra cada realce pelo texto, perto de onde estava.
    private func relocate() {
        let ns = textView.string as NSString
        marks.removeAll { m in
            if m.range.location + m.range.length <= ns.length && ns.substring(with: m.range) == m.text { return false }
            let from = max(0, min(ns.length, m.range.location - 80))
            let r = ns.range(of: m.text, options: [], range: NSRange(location: from, length: ns.length - from))
            if r.location == NSNotFound || r.location > m.range.location + 400 {
                if m === current { current = nil }
                return true
            }
            m.range = r
            return false
        }
        repaint()
    }

    private func repaint() {
        guard let storage = textView.textStorage else { return }
        painting = true
        let sel = textView.selectedRange()
        let all = NSRange(location: 0, length: storage.length)
        storage.beginEditing()
        storage.setAttributes([.font: NSFont.systemFont(ofSize: fontSize), .foregroundColor: NSColor.textColor], range: all)
        for m in marks where m.range.location + m.range.length <= storage.length {
            storage.addAttribute(.backgroundColor, value: m.kind == .doubt ? Self.doubtColor : Self.changedColor, range: m.range)
            storage.addAttribute(.foregroundColor, value: NSColor.black, range: m.range)
            if m === current {
                storage.addAttribute(.font, value: NSFont.boldSystemFont(ofSize: fontSize), range: m.range)
                storage.addAttribute(.underlineStyle, value: NSUnderlineStyle.single.rawValue, range: m.range)
            }
        }
        storage.endEditing()
        if sel.location + sel.length <= storage.length { textView.setSelectedRange(sel) }
        painting = false
    }

    private func updateInfo() {
        infoLabel.stringValue = marks.isEmpty ? "Nenhum trecho para conferir." : "\(marks.count) trecho(s) para conferir"
    }
}
