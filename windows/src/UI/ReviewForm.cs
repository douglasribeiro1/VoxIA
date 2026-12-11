using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using VoxIA.Services;

namespace VoxIA.UI
{
    /// <summary>
    /// Revisão de alta precisão: mostra o texto final em letra grande com os trechos duvidosos realçados.
    /// Ctrl+Enter insere onde estava o cursor; Esc cancela; Tab pula para o próximo realce.
    /// </summary>
    public class ReviewForm : Form
    {
        private static readonly Color ChangedColor = Color.FromArgb(255, 236, 153);  // amarelo: a IA mudou
        private static readonly Color DoubtColor = Color.FromArgb(255, 196, 196);    // vermelho claro: a IA desconfia
        private static readonly Color SelectedOutline = Color.FromArgb(67, 56, 202);

        private readonly List<ReviewMark> _marks;
        private RichTextBox _rtb;
        private Label _lblInfo;
        private Label _lblHeard;
        private Label _lblSuggestion;
        private Label _lblReason;
        private TextBox _txtFix;
        private CheckBox _chkDictionary;
        private Button _btnApply;
        private Button _btnOriginal;
        private Button _btnSuggestion;
        private Button _btnKeep;
        private Panel _detail;
        private ReviewMark _current;
        private bool _painting;
        private float _fontSize;

        public string FinalText { get; private set; }

        public ReviewForm(string finalText, List<ReviewMark> marks, List<string> whisperNotes)
        {
            _marks = marks ?? new List<ReviewMark>();
            _fontSize = Math.Max(10, Math.Min(36, SettingsService.Current.ReviewFontSize));
            BuildUi(whisperNotes);
            _rtb.Text = (finalText ?? "").Replace("\r\n", "\n");
            Repaint();
            UpdateInfo();
            SelectMark(_marks.Count > 0 ? _marks[0] : null);
        }

        private void BuildUi(List<string> whisperNotes)
        {
            Theme.ApplyForm(this, "Revisão de alta precisão — VoxIA", new Size(1000, 640));
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimumSize = new Size(760, 480);
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            KeyPreview = true;
            ShowInTaskbar = true;

            Panel header = Theme.CreateHeader("Confira o texto antes de inserir",
                "Amarelo: a IA mudou o que o Whisper ouviu  ·  Vermelho: a IA desconfia  ·  Tab: próximo realce  ·  Ctrl+Enter: inserir  ·  Esc: cancelar");

            _rtb = new RichTextBox
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                Font = new Font(Theme.FontFamily, _fontSize),
                BackColor = Color.White,
                ForeColor = Theme.Text,
                DetectUrls = false,
                HideSelection = false,
                AcceptsTab = false
            };
            _rtb.MouseUp += (s, e) => { var m = MarkAt(_rtb.SelectionStart); if (m != null) SelectMark(m); };
            _rtb.TextChanged += (s, e) => { if (!_painting) { Relocate(); UpdateInfo(); } };

            Panel textHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(18), BackColor = Color.White };
            textHost.Controls.Add(_rtb);

            _detail = new Panel { Dock = DockStyle.Right, Width = 320, BackColor = Theme.Background, Padding = new Padding(14) };
            int y = 12;
            _detail.Controls.Add(MakeLabel("Trecho selecionado", Theme.CardTitle, ref y, 24));
            _lblHeard = MakeLabel("", Theme.Body, ref y, 44);
            _detail.Controls.Add(_lblHeard);
            _lblSuggestion = MakeLabel("", Theme.Body, ref y, 44);
            _detail.Controls.Add(_lblSuggestion);
            _lblReason = MakeLabel("", Theme.Body, ref y, 64);
            _lblReason.ForeColor = Theme.TextMuted;
            _detail.Controls.Add(_lblReason);

            _detail.Controls.Add(MakeLabel("Corrigir para:", Theme.BodyBold, ref y, 20));
            _txtFix = new TextBox { Location = new Point(14, y), Width = 290, Font = new Font(Theme.FontFamily, 12F) };
            Theme.StyleTextBox(_txtFix);
            _txtFix.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter && !e.Control) { e.SuppressKeyPress = true; ApplyFix(_txtFix.Text); } };
            _detail.Controls.Add(_txtFix);
            y += 40;

            _chkDictionary = new CheckBox { Text = "Adicionar a correção ao dicionário", Checked = true, AutoSize = true, Location = new Point(14, y), BackColor = Theme.Background };
            _detail.Controls.Add(_chkDictionary);
            y += 30;

            _btnApply = MakeButton("Aplicar correção (Enter)", ref y, true);
            _btnApply.Click += (s, e) => ApplyFix(_txtFix.Text);
            _btnSuggestion = MakeButton("Usar sugestão da IA", ref y, false);
            _btnSuggestion.Click += (s, e) => { if (_current != null) ApplyFix(_current.Suggestion); };
            _btnOriginal = MakeButton("Voltar ao que o Whisper ouviu", ref y, false);
            _btnOriginal.Click += (s, e) => { if (_current != null) ApplyFix(_current.Original); };
            _btnKeep = MakeButton("Está certo, manter", ref y, false);
            _btnKeep.Click += (s, e) => KeepCurrent();

            if (whisperNotes != null && whisperNotes.Count > 0)
            {
                y += 6;
                Label notes = MakeLabel("Atenção: o Whisper pode ter pulado fala em " + string.Join("; ", whisperNotes.ToArray()) + ".", Theme.Small, ref y, 80);
                notes.ForeColor = Theme.Warning;
                _detail.Controls.Add(notes);
            }

            Panel footer = Theme.CreateFooter();
            _lblInfo = new Label { AutoSize = true, Location = new Point(18, 20), ForeColor = Theme.TextMuted, BackColor = Color.Transparent };
            Button btnSmaller = new Button { Text = "A−", Size = new Size(44, 32), Location = new Point(300, 12) };
            Button btnBigger = new Button { Text = "A+", Size = new Size(44, 32), Location = new Point(350, 12) };
            Theme.StyleSecondary(btnSmaller);
            Theme.StyleSecondary(btnBigger);
            btnSmaller.Click += (s, e) => ChangeFont(-2);
            btnBigger.Click += (s, e) => ChangeFont(2);
            Button btnCancel = new Button { Text = "Cancelar (Esc)", Size = new Size(150, 34), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            Button btnInsert = new Button { Text = "Inserir (Ctrl+Enter)", Size = new Size(190, 34), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            Theme.StyleSecondary(btnCancel);
            Theme.StylePrimary(btnInsert);
            btnCancel.Click += (s, e) => Cancel();
            btnInsert.Click += (s, e) => Accept();
            footer.Controls.AddRange(new Control[] { _lblInfo, btnSmaller, btnBigger, btnCancel, btnInsert });
            footer.Resize += (s, e) =>
            {
                btnInsert.Location = new Point(footer.Width - btnInsert.Width - 18, 11);
                btnCancel.Location = new Point(btnInsert.Left - btnCancel.Width - 10, 11);
            };

            Controls.Add(textHost);
            Controls.Add(_detail);
            Controls.Add(footer);
            Controls.Add(header);
            Shown += (s, e) => { Activate(); _rtb.Focus(); if (_current != null) FocusMark(_current); };
        }

        private Label MakeLabel(string text, Font font, ref int y, int height)
        {
            var l = new Label { Text = text, Font = font, Location = new Point(14, y), Size = new Size(292, height), ForeColor = Theme.Text, BackColor = Color.Transparent };
            y += height + 4;
            return l;
        }

        private Button MakeButton(string text, ref int y, bool primary)
        {
            var b = new Button { Text = text, Location = new Point(14, y), Size = new Size(290, 32), Cursor = Cursors.Hand };
            if (primary) Theme.StylePrimary(b); else Theme.StyleSecondary(b);
            _detail.Controls.Add(b);
            y += 38;
            return b;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Enter)) { Accept(); return true; }
            if (keyData == Keys.Escape) { Cancel(); return true; }
            if (keyData == Keys.Tab || keyData == (Keys.Shift | Keys.Tab))
            {
                if (_marks.Count > 0) { Step(keyData == Keys.Tab ? 1 : -1); return true; }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void Accept()
        {
            FinalText = _rtb.Text;
            DialogResult = DialogResult.OK;
            Close();
        }

        private void Cancel()
        {
            FinalText = null;
            DialogResult = DialogResult.Cancel;
            Close();
        }

        private void ChangeFont(int delta)
        {
            _fontSize = Math.Max(10, Math.Min(36, _fontSize + delta));
            _rtb.Font = new Font(Theme.FontFamily, _fontSize);
            Repaint();
            try { SettingsService.Current.ReviewFontSize = (int)_fontSize; SettingsService.Save(); } catch { }
        }

        private void Step(int dir)
        {
            if (_marks.Count == 0) return;
            int i = _current != null ? _marks.IndexOf(_current) : -1;
            i = (i + dir + _marks.Count) % _marks.Count;
            SelectMark(_marks[i]);
            FocusMark(_marks[i]);
            _txtFix.Focus();
            _txtFix.SelectAll();
        }

        private ReviewMark MarkAt(int index)
        {
            foreach (var m in _marks)
                if (index >= m.Start && index <= m.Start + m.Length) return m;
            return null;
        }

        private void FocusMark(ReviewMark m)
        {
            _painting = true;
            _rtb.Select(m.Start, m.Length);
            _rtb.ScrollToCaret();
            _painting = false;
        }

        private void SelectMark(ReviewMark m)
        {
            _current = m;
            bool has = m != null;
            _txtFix.Enabled = _btnApply.Enabled = _btnKeep.Enabled = _chkDictionary.Enabled = has;
            _btnOriginal.Enabled = has && !string.IsNullOrEmpty(m.Original) && m.Original != m.Text;
            _btnSuggestion.Enabled = has && !string.IsNullOrEmpty(m.Suggestion) && m.Suggestion != m.Text;
            if (!has)
            {
                _lblHeard.Text = _marks.Count == 0 ? "Nenhum trecho duvidoso. Confira o texto e aperte Ctrl+Enter." : "Clique num trecho realçado.";
                _lblSuggestion.Text = _lblReason.Text = "";
                _txtFix.Text = "";
                return;
            }
            _lblHeard.Text = "Whisper ouviu: " + (string.IsNullOrEmpty(m.Original) ? "(igual ao texto)" : "\"" + m.Original + "\"");
            _lblSuggestion.Text = string.IsNullOrEmpty(m.Suggestion) ? "Texto atual: \"" + m.Text + "\"" : "Sugestão da IA: \"" + m.Suggestion + "\"";
            _lblReason.Text = m.Reason ?? "";
            _txtFix.Text = !string.IsNullOrEmpty(m.Suggestion) ? m.Suggestion : m.Text;
            Repaint();
        }

        private void ApplyFix(string newText)
        {
            var m = _current;
            if (m == null || newText == null) return;
            newText = newText.Trim();
            if (newText.Length == 0) return;
            string wrong = m.Text;

            _painting = true;
            _rtb.Select(m.Start, m.Length);
            _rtb.SelectedText = newText;
            _painting = false;
            int delta = newText.Length - m.Length;
            foreach (var o in _marks)
                if (o != m && o.Start > m.Start) o.Start += delta;

            if (_chkDictionary.Checked)
            {
                try
                {
                    if (!string.Equals(wrong, newText, StringComparison.Ordinal))
                        DictionaryService.AddOrUpdate(wrong, newText);
                    if (!string.IsNullOrEmpty(m.Original) && !string.Equals(m.Original, wrong, StringComparison.Ordinal)
                        && !string.Equals(m.Original, newText, StringComparison.Ordinal) && m.Original.Length <= 40)
                        DictionaryService.AddOrUpdate(m.Original, newText);
                }
                catch (Exception ex) { Logger.LogWarning("Review: dictionary update failed: " + ex.Message); }
            }
            RemoveCurrent();
        }

        private void KeepCurrent()
        {
            if (_current == null) return;
            if (_chkDictionary.Checked && _current.Kind == ReviewMark.KindDoubt && _current.Text.Length <= 40)
            {
                // O termo estava certo e a IA não o conhecia: entra como vocabulário
                try { DictionaryService.AddOrUpdate(_current.Text, _current.Text, true); } catch { }
            }
            RemoveCurrent();
        }

        private void RemoveCurrent()
        {
            int i = _marks.IndexOf(_current);
            _marks.Remove(_current);
            _current = null;
            Repaint();
            UpdateInfo();
            if (_marks.Count > 0)
            {
                var next = _marks[Math.Min(Math.Max(i, 0), _marks.Count - 1)];
                SelectMark(next);
                FocusMark(next);
                _txtFix.Focus();
                _txtFix.SelectAll();
            }
            else
            {
                SelectMark(null);
                _rtb.Focus();
            }
        }

        /// <summary>Depois de uma edição livre, reencontra cada realce pelo texto, perto de onde estava.</summary>
        private void Relocate()
        {
            string text = _rtb.Text;
            for (int i = _marks.Count - 1; i >= 0; i--)
            {
                var m = _marks[i];
                bool same = m.Start >= 0 && m.Start + m.Length <= text.Length && string.CompareOrdinal(text, m.Start, m.Text, 0, m.Length) == 0;
                if (same) continue;
                int from = Math.Max(0, Math.Min(text.Length, m.Start - 80));
                int idx = text.IndexOf(m.Text, from, StringComparison.Ordinal);
                if (idx < 0 || idx > m.Start + 400) { if (m == _current) _current = null; _marks.RemoveAt(i); }
                else m.Start = idx;
            }
            Repaint();
        }

        private void Repaint()
        {
            if (_rtb == null) return;
            _painting = true;
            int selStart = _rtb.SelectionStart, selLen = _rtb.SelectionLength;
            _rtb.SuspendLayout();
            _rtb.SelectAll();
            _rtb.SelectionBackColor = Color.White;
            _rtb.SelectionFont = new Font(Theme.FontFamily, _fontSize);
            foreach (var m in _marks)
            {
                if (m.Start < 0 || m.Start + m.Length > _rtb.TextLength) continue;
                _rtb.Select(m.Start, m.Length);
                _rtb.SelectionBackColor = m.Kind == ReviewMark.KindDoubt ? DoubtColor : ChangedColor;
                if (m == _current) _rtb.SelectionFont = new Font(Theme.FontFamily, _fontSize, FontStyle.Bold | FontStyle.Underline);
            }
            _rtb.Select(selStart, selLen);
            _rtb.ResumeLayout();
            _painting = false;
        }

        private void UpdateInfo()
        {
            if (_lblInfo == null) return;
            _lblInfo.Text = _marks.Count == 0 ? "Nenhum trecho para conferir." : string.Format("{0} trecho(s) para conferir", _marks.Count);
        }
    }
}
