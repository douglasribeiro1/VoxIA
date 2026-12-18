using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using VoxIA.Services;

namespace VoxIA.UI
{
    /// <summary>
    /// Revisão de alta precisão: mostra o texto final em letra grande para o usuário corrigir livremente.
    /// Não marca "erros" automaticamente (a detecção era imprecisa e pegava pedaços de palavras).
    /// Ao inserir, as palavras que o usuário trocou são oferecidas para entrar no dicionário.
    /// Ctrl+Enter insere onde estava o cursor; Esc cancela.
    /// </summary>
    public class ReviewForm : Form
    {
        private readonly string _originalText;
        private RichTextBox _rtb;
        private Label _lblInfo;
        private float _fontSize;
        private readonly string _whisperText;
        private Button _btnRevise;
        private Button _btnUndoRevise;
        private Label _lblReviseStatus;
        private string _beforeRevision;

        public string FinalText { get; private set; }

        // marks é mantido na assinatura por compatibilidade, mas não é mais usado.
        public ReviewForm(string finalText, List<ReviewMark> marks, List<string> whisperNotes)
            : this(finalText, marks, whisperNotes, null) { }

        public ReviewForm(string finalText, List<ReviewMark> marks, List<string> whisperNotes, string whisperText)
        {
            _whisperText = whisperText;
            _originalText = (finalText ?? "").Replace("\r\n", "\n");
            _fontSize = Math.Max(10, Math.Min(36, SettingsService.Current.ReviewFontSize));
            BuildUi(whisperNotes);
            _rtb.Text = _originalText;
            _rtb.SelectionStart = _rtb.TextLength;
            UpdateInfo();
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
            DoubleBuffered = true;

            Panel header = Theme.CreateHeader("Confira o texto antes de inserir",
                "Corrija direto no texto ou use Revisar com IA  ·  Ctrl+Enter: inserir  ·  Esc: cancelar");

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
            _rtb.TextChanged += (s, e) => UpdateInfo();

            Panel textHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(18), BackColor = Color.White };
            textHost.Controls.Add(_rtb);

            Panel side = new Panel { Dock = DockStyle.Right, Width = 280, BackColor = Theme.Background, Padding = new Padding(14) };
            int y = 12;
            side.Controls.Add(MakeLabel("Como revisar", Theme.CardTitle, ref y, 24));
            side.Controls.Add(MakeLabel("Clique no texto e corrija como num editor comum.", Theme.Body, ref y, 44));
y += 8;
            side.Controls.Add(MakeLabel("Revisão por IA", Theme.CardTitle, ref y, 24));
            Label tip = MakeLabel("A IA relê o texto com mais liberdade: corrige palavras mal entendidas, melhora a redação e segue as instruções do perfil, sem inventar nada.", Theme.Body, ref y, 84);
            tip.ForeColor = Theme.TextMuted;
            side.Controls.Add(tip);
            _btnRevise = new Button { Text = "✨ Revisar com IA", Location = new Point(14, y), Size = new Size(250, 36), Cursor = Cursors.Hand };
            Theme.StylePrimary(_btnRevise);
            _btnRevise.Click += async (s, e) => await ReviseWithAiAsync();
            side.Controls.Add(_btnRevise);
            y += 42;
            _btnUndoRevise = new Button { Text = "↶ Desfazer revisão", Location = new Point(14, y), Size = new Size(250, 32), Cursor = Cursors.Hand, Visible = false };
            Theme.StyleSecondary(_btnUndoRevise);
            _btnUndoRevise.Click += (s, e) => UndoRevision();
            side.Controls.Add(_btnUndoRevise);
            y += 38;
            _lblReviseStatus = MakeLabel("", Theme.Small, ref y, 40);
            _lblReviseStatus.ForeColor = Theme.TextMuted;
            side.Controls.Add(_lblReviseStatus);

            if (whisperNotes != null && whisperNotes.Count > 0)
            {
                y += 6;
                Label notes = MakeLabel("Atenção: o Whisper pode ter pulado fala em " + string.Join("; ", whisperNotes.ToArray()) + ".", Theme.Small, ref y, 80);
                notes.ForeColor = Theme.Warning;
                side.Controls.Add(notes);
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
            Controls.Add(side);
            Controls.Add(footer);
            Controls.Add(header);
            Shown += (s, e) => { Activate(); _rtb.Focus(); };
        }

        private Label MakeLabel(string text, Font font, ref int y, int height)
        {
            var l = new Label { Text = text, Font = font, Location = new Point(14, y), Size = new Size(252, height), ForeColor = Theme.Text, BackColor = Color.Transparent };
            y += height + 4;
            return l;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Enter)) { Accept(); return true; }
            if (keyData == Keys.Escape) { Cancel(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void Accept()
        {
            FinalText = _rtb.Text;
            DialogResult = DialogResult.OK;
            Close();
        }

        private async System.Threading.Tasks.Task ReviseWithAiAsync()
        {
            string current = _rtb.Text;
            if (string.IsNullOrWhiteSpace(current)) return;
            _btnRevise.Enabled = false;
            _btnRevise.Text = "Revisando...";
            _lblReviseStatus.Text = "A IA está revisando o texto. Aguarde alguns segundos.";
            _lblReviseStatus.ForeColor = Theme.TextMuted;
            string revised = null;
            try { revised = await TextCorrectionService.ReviseTextAsync(current, _whisperText); } catch { }
            if (IsDisposed) return;
            _btnRevise.Enabled = true;
            _btnRevise.Text = "✨ Revisar com IA";
            if (string.IsNullOrWhiteSpace(revised))
            {
                _lblReviseStatus.Text = "Não foi possível revisar agora (internet ou limite da Groq). O texto não foi alterado.";
                _lblReviseStatus.ForeColor = Theme.Warning;
                return;
            }
            _beforeRevision = current;
            _rtb.Text = revised.Replace("\r\n", "\n");
            _rtb.SelectionStart = _rtb.TextLength;
            _btnUndoRevise.Visible = true;
            _lblReviseStatus.Text = "Texto revisado. Confira e, se não gostar, clique em Desfazer.";
            _rtb.Focus();
        }

        private void UndoRevision()
        {
            if (_beforeRevision == null) return;
            _rtb.Text = _beforeRevision;
            _beforeRevision = null;
            _btnUndoRevise.Visible = false;
            _lblReviseStatus.Text = "Revisão desfeita.";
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
            try { SettingsService.Current.ReviewFontSize = (int)_fontSize; SettingsService.Save(); } catch { }
        }

        private void UpdateInfo()
        {
            if (_lblInfo == null) return;
            _lblInfo.Text = _rtb.Text == _originalText ? "Texto sem alterações." : "Texto editado.";
        }
    }
}
