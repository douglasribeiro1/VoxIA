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

        public string FinalText { get; private set; }

        // marks é mantido na assinatura por compatibilidade, mas não é mais usado.
        public ReviewForm(string finalText, List<ReviewMark> marks, List<string> whisperNotes)
        {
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
                "Corrija o que quiser direto no texto  ·  Ctrl+Enter: inserir  ·  Esc: cancelar");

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
            Label tip = MakeLabel("Ao inserir, o VoxIA mostra as palavras que você trocou e pergunta se quer guardá-las no dicionário, para acertar das próximas vezes.", Theme.Body, ref y, 84);
            tip.ForeColor = Theme.TextMuted;
            side.Controls.Add(tip);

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
            try
            {
                var pairs = WordDiff.ChangedPairs(_originalText, FinalText);
                if (pairs.Count > 0)
                {
                    using (var dlg = new DictionaryConfirmForm(pairs))
                    {
                        dlg.TopMost = true;
                        if (dlg.ShowDialog(this) == DialogResult.OK)
                        {
                            foreach (var p in dlg.SelectedPairs)
                            {
                                try { DictionaryService.AddOrUpdate(p.Key, p.Value); }
                                catch (Exception ex) { Logger.LogWarning("Review: dictionary update failed: " + ex.Message); }
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { Logger.LogWarning("Review: word diff failed: " + ex.Message); }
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
            try { SettingsService.Current.ReviewFontSize = (int)_fontSize; SettingsService.Save(); } catch { }
        }

        private void UpdateInfo()
        {
            if (_lblInfo == null) return;
            _lblInfo.Text = _rtb.Text == _originalText ? "Texto sem alterações." : "Texto editado.";
        }
    }

    /// <summary>Compara o texto antes/depois da revisão e acha as palavras que o usuário trocou.</summary>
    internal static class WordDiff
    {
        public static List<KeyValuePair<string, string>> ChangedPairs(string before, string after)
        {
            var result = new List<KeyValuePair<string, string>>();
            string[] a = Tokens(before);
            string[] b = Tokens(after);
            if (a.Length == 0 || b.Length == 0 || (long)a.Length * b.Length > 4000000) return result;

            // LCS por palavra (ignorando maiúsculas e pontuação)
            int n = a.Length, m = b.Length;
            int[,] dp = new int[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--)
                for (int j = m - 1; j >= 0; j--)
                    dp[i, j] = Same(a[i], b[j]) ? dp[i + 1, j + 1] + 1 : Math.Max(dp[i + 1, j], dp[i, j + 1]);

            int x = 0, y = 0;
            var delA = new List<string>();
            var insB = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (x < n || y < m)
            {
                if (x < n && y < m && Same(a[x], b[y]))
                {
                    Flush(delA, insB, result, seen);
                    x++; y++;
                }
                else if (y < m && (x >= n || dp[x, y + 1] >= dp[x + 1, y])) { insB.Add(b[y]); y++; }
                else { delA.Add(a[x]); x++; }
            }
            Flush(delA, insB, result, seen);
            return result;
        }

        private static void Flush(List<string> del, List<string> ins, List<KeyValuePair<string, string>> result, HashSet<string> seen)
        {
            // Só troca de 1 a 3 palavras por 1 a 3 palavras vira sugestão de dicionário
            if (del.Count >= 1 && del.Count <= 3 && ins.Count >= 1 && ins.Count <= 3)
            {
                string wrong = Clean(string.Join(" ", del.ToArray()));
                string right = Clean(string.Join(" ", ins.ToArray()));
                if (wrong.Length > 0 && right.Length > 0 && wrong.Length <= 40 && right.Length <= 40
                    && !string.Equals(wrong, right, StringComparison.OrdinalIgnoreCase)
                    && seen.Add(wrong + "\u0001" + right))
                    result.Add(new KeyValuePair<string, string>(wrong, right));
            }
            del.Clear();
            ins.Clear();
        }

        private static string[] Tokens(string s)
        {
            return (s ?? "").Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private static bool Same(string a, string b)
        {
            return string.Equals(Clean(a), Clean(b), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Tira pontuação das pontas: "palavra," vira "palavra".</summary>
        private static string Clean(string s)
        {
            int start = 0, end = s.Length - 1;
            while (start <= end && !char.IsLetterOrDigit(s[start])) start++;
            while (end >= start && !char.IsLetterOrDigit(s[end])) end--;
            return start > end ? "" : s.Substring(start, end - start + 1);
        }
    }

    /// <summary>Pergunta quais das palavras corrigidas devem entrar no dicionário.</summary>
    internal class DictionaryConfirmForm : Form
    {
        private readonly List<KeyValuePair<string, string>> _pairs;
        private readonly CheckedListBox _list;

        public List<KeyValuePair<string, string>> SelectedPairs { get; private set; }

        public DictionaryConfirmForm(List<KeyValuePair<string, string>> pairs)
        {
            _pairs = pairs;
            SelectedPairs = new List<KeyValuePair<string, string>>();
            Theme.ApplyForm(this, "Adicionar ao dicionário? — VoxIA", new Size(520, 400));
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;

            Label lbl = new Label
            {
                Text = "Você corrigiu estas palavras. Marque as que quer guardar no dicionário, para o VoxIA já escrever certo nas próximas vezes:",
                Dock = DockStyle.Top, Height = 56, Padding = new Padding(14, 12, 14, 0),
                ForeColor = Theme.Text, BackColor = Color.Transparent, Font = Theme.Body
            };

            _list = new CheckedListBox
            {
                Dock = DockStyle.Fill, CheckOnClick = true, BorderStyle = BorderStyle.None,
                Font = new Font(Theme.FontFamily, 11F), IntegralHeight = false
            };
            foreach (var p in pairs) _list.Items.Add("\"" + p.Key + "\"  →  \"" + p.Value + "\"", false);
            Panel listHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 4, 14, 4), BackColor = Color.White };
            listHost.Controls.Add(_list);

            Panel footer = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Theme.Background };
            Button btnNo = new Button { Text = "Não adicionar", Size = new Size(140, 34), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            Button btnYes = new Button { Text = "Adicionar marcadas", Size = new Size(170, 34), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            Theme.StyleSecondary(btnNo);
            Theme.StylePrimary(btnYes);
            btnNo.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            btnYes.Click += (s, e) =>
            {
                foreach (int i in _list.CheckedIndices) SelectedPairs.Add(_pairs[i]);
                DialogResult = DialogResult.OK;
                Close();
            };
            footer.Controls.AddRange(new Control[] { btnNo, btnYes });
            footer.Resize += (s, e) =>
            {
                btnYes.Location = new Point(footer.Width - btnYes.Width - 14, 11);
                btnNo.Location = new Point(btnYes.Left - btnNo.Width - 10, 11);
            };
            AcceptButton = btnYes;
            CancelButton = btnNo;

            Controls.Add(listHost);
            Controls.Add(footer);
            Controls.Add(lbl);
        }
    }
}
