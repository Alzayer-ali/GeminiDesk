using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace GeminiDesk.Services;

/// <summary>
/// Converts Gemini Markdown responses into clean, selectable WPF FlowDocuments
/// with automatic per-paragraph Arabic/RTL detection, headings, lists, inline code,
/// links, and styled dark code blocks.
/// </summary>
public static partial class PillMarkdownRenderer
{
    private static readonly FontFamily BodyFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily ArabicBodyFont = new("Segoe UI");
    private static readonly FontFamily MonoFont = new("Consolas, Cascadia Mono");
    private static readonly FontFamily MathFont = new("Cambria Math, Segoe UI Variable Text, Segoe UI");

    private sealed record MarkdownPalette(
        Brush PrimaryText,
        Brush Heading,
        Brush MutedText,
        Brush Accent,
        Brush InlineCodeBg,
        Brush CodeBlockBg,
        Brush CodeBlockBorder,
        Brush MathBlockBg,
        Brush MathBlockBorder,
        Brush MathText,
        Brush QuoteBorder,
        Brush Divider);

    private static readonly MarkdownPalette DarkPalette = new(
        PrimaryText: Freeze(Color.FromRgb(0xEC, 0xEE, 0xF0)),
        Heading: Freeze(Color.FromRgb(0xFF, 0xFF, 0xFF)),
        MutedText: Freeze(Color.FromRgb(0x9A, 0xA0, 0xA6)),
        Accent: Freeze(Color.FromRgb(0xA8, 0xC7, 0xFA)),
        InlineCodeBg: Freeze(Color.FromRgb(0x21, 0x24, 0x2B)),
        CodeBlockBg: Freeze(Color.FromRgb(0x0D, 0x0F, 0x14)),
        CodeBlockBorder: Freeze(Color.FromRgb(0x23, 0x26, 0x2E)),
        MathBlockBg: Freeze(Color.FromRgb(0x0B, 0x0E, 0x16)),
        MathBlockBorder: Freeze(Color.FromRgb(0x1E, 0x24, 0x33)),
        MathText: Freeze(Color.FromRgb(0xF3, 0xF5, 0xF8)),
        QuoteBorder: Freeze(Color.FromRgb(0x4E, 0x55, 0x62)),
        Divider: Freeze(Color.FromRgb(0x23, 0x26, 0x2C)));

    private static readonly MarkdownPalette LightPalette = new(
        PrimaryText: Freeze(Color.FromRgb(0x1F, 0x1F, 0x1F)),
        Heading: Freeze(Color.FromRgb(0x11, 0x13, 0x15)),
        MutedText: Freeze(Color.FromRgb(0x5F, 0x63, 0x68)),
        Accent: Freeze(Color.FromRgb(0x0B, 0x57, 0xD0)),
        InlineCodeBg: Freeze(Color.FromRgb(0xEE, 0xF2, 0xF7)),
        CodeBlockBg: Freeze(Color.FromRgb(0xF6, 0xF8, 0xFA)),
        CodeBlockBorder: Freeze(Color.FromRgb(0xDC, 0xE1, 0xE8)),
        MathBlockBg: Freeze(Color.FromRgb(0xF5, 0xF7, 0xFB)),
        MathBlockBorder: Freeze(Color.FromRgb(0xDC, 0xE3, 0xEF)),
        MathText: Freeze(Color.FromRgb(0x11, 0x13, 0x15)),
        QuoteBorder: Freeze(Color.FromRgb(0xB8, 0xC4, 0xD4)),
        Divider: Freeze(Color.FromRgb(0xE2, 0xE7, 0xEF)));

    [GeneratedRegex(@"^(\s*)(#{1,4})\s+(.+)$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^(\s*)[-*•]\s+(.+)$")]
    private static partial Regex BulletRegex();

    [GeneratedRegex(@"^(\s*)(\d+)\.\s+(.+)$")]
    private static partial Regex NumberedRegex();

    [GeneratedRegex(@"(\[[^\]]+\]\((?:https?|file)://[^\s)]+\)|`[^`\r\n]+`|\$\$[^$\r\n]+\$\$|\$(?!\s)(?!\d+(?:[.,]\d+)?\s+[^$+\-*/=^_\\{}]+\$)[^$\r\n]+(?<!\s)\$|\*\*[^*\r\n]+\*\*|__[^_\r\n]+__|\*[^*\r\n]+\*)")]
    private static partial Regex InlineTokenRegex();

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static bool IsRtlText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        int rtlCount = 0;
        int ltrCount = 0;
        foreach (char c in text)
        {
            if ((c >= '\u0590' && c <= '\u08FF') ||
                (c >= '\uFB1D' && c <= '\uFDFF') ||
                (c >= '\uFE70' && c <= '\uFEFF'))
            {
                rtlCount++;
            }
            else if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))
            {
                ltrCount++;
            }
        }

        if (rtlCount == 0) return false;
        return rtlCount * 2 >= ltrCount;
    }

    public static FlowDocument Render(string markdown, bool isLightTheme = false)
    {
        var palette = isLightTheme ? LightPalette : DarkPalette;

        var doc = new FlowDocument
        {
            PagePadding = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = palette.PrimaryText,
            FontFamily = BodyFont,
            FontSize = 14.5,
            LineHeight = 23,
            TextAlignment = TextAlignment.Left
        };

        if (string.IsNullOrWhiteSpace(markdown))
            return doc;

        string normalized = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');

        bool inCodeFence = false;
        string codeLang = string.Empty;
        var codeLines = new List<string>();
        bool inMathBlock = false;
        var mathLines = new List<string>();
        var paragraphBuffer = new List<string>();

        void FlushParagraph()
        {
            if (paragraphBuffer.Count == 0) return;
            string joined = string.Join("\n", paragraphBuffer).Trim();
            paragraphBuffer.Clear();
            if (string.IsNullOrEmpty(joined)) return;

            bool rtl = IsRtlText(joined);
            var p = CreateStyledParagraph(rtl, marginBottom: 8);
            AppendFormattedLines(p.Inlines, joined, palette);
            doc.Blocks.Add(p);
        }

        void FlushCodeBlock()
        {
            string codeText = string.Join("\n", codeLines);
            codeLines.Clear();

            var container = new Section
            {
                FlowDirection = FlowDirection.LeftToRight,
                Background = palette.CodeBlockBg,
                BorderBrush = palette.CodeBlockBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 4, 0, 10)
            };

            if (!string.IsNullOrWhiteSpace(codeLang))
            {
                var langPara = new Paragraph(new Run(codeLang.Trim())
                {
                    Foreground = palette.MutedText,
                    FontFamily = BodyFont,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold
                })
                {
                    Margin = new Thickness(0, 0, 0, 6),
                    LineHeight = 16,
                    FlowDirection = FlowDirection.LeftToRight
                };
                container.Blocks.Add(langPara);
            }

            var codePara = new Paragraph(new Run(codeText)
            {
                FontFamily = MonoFont,
                FontSize = 12.8,
                Foreground = palette.PrimaryText
            })
            {
                Margin = new Thickness(0),
                LineHeight = 19,
                FlowDirection = FlowDirection.LeftToRight
            };
            container.Blocks.Add(codePara);
            doc.Blocks.Add(container);
            codeLang = string.Empty;
        }

        void FlushMathBlock()
        {
            string tex = string.Join("\n", mathLines).Trim();
            mathLines.Clear();
            if (string.IsNullOrEmpty(tex)) return;

            var mathPara = new Paragraph
            {
                FlowDirection = FlowDirection.LeftToRight,
                TextAlignment = TextAlignment.Center,
                FontFamily = MathFont,
                FontSize = 16,
                LineHeight = 26,
                Foreground = palette.MathText,
                Margin = new Thickness(0)
            };
            AppendMathInlines(mathPara.Inlines, tex, baseFontSize: 16, isDisplay: true, palette);

            var container = new Section
            {
                FlowDirection = FlowDirection.LeftToRight,
                Background = palette.MathBlockBg,
                BorderBrush = palette.MathBlockBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 4, 0, 10)
            };
            container.Blocks.Add(mathPara);
            doc.Blocks.Add(container);
        }

        foreach (string rawLine in lines)
        {
            string trimmed = rawLine.Trim();

            if (!inCodeFence && trimmed.StartsWith("$$", StringComparison.Ordinal))
            {
                if (!inMathBlock)
                {
                    FlushParagraph();
                    // Single-line $$ ... $$
                    if (trimmed.Length > 4 && trimmed.EndsWith("$$", StringComparison.Ordinal))
                    {
                        mathLines.Add(trimmed[2..^2].Trim());
                        FlushMathBlock();
                    }
                    else
                    {
                        inMathBlock = true;
                        string rest = trimmed[2..].Trim();
                        if (!string.IsNullOrEmpty(rest))
                            mathLines.Add(rest);
                    }
                }
                else
                {
                    inMathBlock = false;
                    FlushMathBlock();
                }
                continue;
            }

            if (inMathBlock)
            {
                if (trimmed.EndsWith("$$", StringComparison.Ordinal))
                {
                    string before = trimmed[..^2].Trim();
                    if (!string.IsNullOrEmpty(before))
                        mathLines.Add(before);
                    inMathBlock = false;
                    FlushMathBlock();
                }
                else
                {
                    mathLines.Add(rawLine);
                }
                continue;
            }

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                if (!inCodeFence)
                {
                    FlushParagraph();
                    inCodeFence = true;
                    codeLang = trimmed[3..].Trim();
                }
                else
                {
                    inCodeFence = false;
                    FlushCodeBlock();
                }
                continue;
            }

            if (inCodeFence)
            {
                codeLines.Add(rawLine);
                continue;
            }

            if (string.IsNullOrWhiteSpace(rawLine))
            {
                FlushParagraph();
                continue;
            }

            // Horizontal rule
            if (trimmed is "---" or "***" or "___")
            {
                FlushParagraph();
                var hr = new BlockUIContainer(new Border
                {
                    Height = 1,
                    Background = palette.Divider,
                    Margin = new Thickness(0, 6, 0, 8)
                })
                {
                    Margin = new Thickness(0)
                };
                doc.Blocks.Add(hr);
                continue;
            }

            // Heading
            var hMatch = HeadingRegex().Match(rawLine);
            if (hMatch.Success)
            {
                FlushParagraph();
                int level = hMatch.Groups[2].Value.Length;
                string hText = hMatch.Groups[3].Value.Trim();
                bool rtl = IsRtlText(hText);
                var hp = CreateStyledParagraph(rtl, marginBottom: 6);
                hp.Margin = new Thickness(0, level == 1 ? 8 : 6, 0, 6);
                hp.FontWeight = FontWeights.SemiBold;
                hp.Foreground = palette.Heading;
                hp.FontSize = level switch
                {
                    1 => 18,
                    2 => 16.5,
                    _ => 15.5
                };
                AppendInlines(hp.Inlines, hText, palette);
                doc.Blocks.Add(hp);
                continue;
            }

            // Blockquote
            if (trimmed.StartsWith("> ", StringComparison.Ordinal) || trimmed == ">")
            {
                FlushParagraph();
                string qText = trimmed.Length > 1 ? trimmed[1..].TrimStart() : string.Empty;
                bool rtl = IsRtlText(qText);
                var qp = CreateStyledParagraph(rtl, marginBottom: 6);
                qp.BorderBrush = palette.QuoteBorder;
                qp.BorderThickness = rtl ? new Thickness(0, 0, 3, 0) : new Thickness(3, 0, 0, 0);
                qp.Padding = rtl ? new Thickness(0, 2, 10, 2) : new Thickness(10, 2, 0, 2);
                qp.Foreground = palette.MutedText;
                AppendInlines(qp.Inlines, qText, palette);
                doc.Blocks.Add(qp);
                continue;
            }

            // Bullet list item
            var bMatch = BulletRegex().Match(rawLine);
            if (bMatch.Success)
            {
                FlushParagraph();
                string itemText = bMatch.Groups[2].Value.Trim();
                bool rtl = IsRtlText(itemText);
                var bp = CreateStyledParagraph(rtl, marginBottom: 4);
                bp.Margin = rtl ? new Thickness(0, 0, 14, 4) : new Thickness(14, 0, 0, 4);
                bp.TextIndent = -12;
                bp.Inlines.Add(new Run("•  ") { Foreground = palette.Accent, FontWeight = FontWeights.Bold });
                AppendInlines(bp.Inlines, itemText, palette);
                doc.Blocks.Add(bp);
                continue;
            }

            // Numbered list item
            var nMatch = NumberedRegex().Match(rawLine);
            if (nMatch.Success)
            {
                FlushParagraph();
                string num = nMatch.Groups[2].Value;
                string itemText = nMatch.Groups[3].Value.Trim();
                bool rtl = IsRtlText(itemText);
                var np = CreateStyledParagraph(rtl, marginBottom: 4);
                np.Margin = rtl ? new Thickness(0, 0, 18, 4) : new Thickness(18, 0, 0, 4);
                np.TextIndent = -16;
                np.Inlines.Add(new Run($"{num}. ") { Foreground = palette.Accent, FontWeight = FontWeights.SemiBold });
                AppendInlines(np.Inlines, itemText, palette);
                doc.Blocks.Add(np);
                continue;
            }

            paragraphBuffer.Add(rawLine);
        }

        if (inCodeFence && codeLines.Count > 0)
        {
            FlushCodeBlock();
        }
        else if (inMathBlock && mathLines.Count > 0)
        {
            FlushMathBlock();
        }
        else
        {
            FlushParagraph();
        }

        return doc;
    }

    private static Paragraph CreateStyledParagraph(bool rtl, double marginBottom)
    {
        return new Paragraph
        {
            FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            FontFamily = rtl ? ArabicBodyFont : BodyFont,
            FontSize = rtl ? 15.5 : 14.5,
            LineHeight = rtl ? 26 : 23,
            Margin = new Thickness(0, 0, 0, marginBottom),
            TextAlignment = TextAlignment.Left
        };
    }

    private static void AppendFormattedLines(InlineCollection inlines, string text, MarkdownPalette palette)
    {
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) inlines.Add(new LineBreak());
            AppendInlines(inlines, lines[i], palette);
        }
    }

    private static void AppendInlines(InlineCollection inlines, string line, MarkdownPalette palette)
    {
        if (string.IsNullOrEmpty(line)) return;

        int pos = 0;
        foreach (Match m in InlineTokenRegex().Matches(line))
        {
            if (m.Index > pos)
            {
                inlines.Add(new Run(line[pos..m.Index]));
            }

            string tok = m.Value;
            if (tok.StartsWith('`') && tok.EndsWith('`') && tok.Length >= 2)
            {
                inlines.Add(new Run(" " + tok[1..^1] + " ")
                {
                    FontFamily = MonoFont,
                    FontSize = 13,
                    Background = palette.InlineCodeBg,
                    Foreground = palette.Accent
                });
            }
            else if (tok.StartsWith("$$", StringComparison.Ordinal) && tok.EndsWith("$$", StringComparison.Ordinal) && tok.Length > 4)
            {
                inlines.Add(CreateInlineMathSpan(tok[2..^2].Trim(), baseFontSize: 15, palette));
            }
            else if (tok.StartsWith('$') && tok.EndsWith('$') && tok.Length >= 3)
            {
                inlines.Add(CreateInlineMathSpan(tok[1..^1].Trim(), baseFontSize: 15, palette));
            }
            else if ((tok.StartsWith("**", StringComparison.Ordinal) && tok.EndsWith("**", StringComparison.Ordinal)) ||
                     (tok.StartsWith("__", StringComparison.Ordinal) && tok.EndsWith("__", StringComparison.Ordinal)))
            {
                inlines.Add(new Bold(new Run(tok[2..^2]) { Foreground = palette.Heading }));
            }
            else if (tok.StartsWith('*') && tok.EndsWith('*') && tok.Length >= 2)
            {
                inlines.Add(new Italic(new Run(tok[1..^1])));
            }
            else if (tok.StartsWith('[') && tok.EndsWith(')'))
            {
                int mid = tok.IndexOf("](", StringComparison.Ordinal);
                if (mid > 1)
                {
                    string label = tok[1..mid].Trim('`');
                    string url = tok[(mid + 2)..^1];
                    if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                        (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                         uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                         uri.Scheme.Equals(Uri.UriSchemeFile, StringComparison.OrdinalIgnoreCase)))
                    {
                        var link = new Hyperlink(new Run(label))
                        {
                            NavigateUri = uri,
                            Foreground = palette.Accent,
                            TextDecorations = null
                        };
                        link.RequestNavigate += (_, e) =>
                        {
                            try
                            {
                                string target = e.Uri.IsFile ? e.Uri.LocalPath : e.Uri.AbsoluteUri;
                                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                            }
                            catch
                            {
                            }
                            e.Handled = true;
                        };
                        inlines.Add(link);
                    }
                    else
                    {
                        inlines.Add(new Run(label));
                    }
                }
                else
                {
                    inlines.Add(new Run(tok));
                }
            }
            else
            {
                inlines.Add(new Run(tok));
            }

            pos = m.Index + m.Length;
        }

        if (pos < line.Length)
        {
            inlines.Add(new Run(line[pos..]));
        }
    }

    // -------------------------------------------------------------------------
    // Native WPF LaTeX Math Renderer (Inline + Display, RTL-safe)
    // -------------------------------------------------------------------------

    private static readonly Dictionary<string, string> LatexSymbols = new(StringComparer.Ordinal)
    {
        // Operators & relations
        ["times"] = "×", ["cdot"] = "·", ["div"] = "÷", ["pm"] = "±", ["mp"] = "∓",
        ["neq"] = "≠", ["ne"] = "≠", ["leq"] = "≤", ["le"] = "≤", ["geq"] = "≥", ["ge"] = "≥",
        ["approx"] = "≈", ["equiv"] = "≡", ["sim"] = "∼", ["simeq"] = "≃", ["cong"] = "≅",
        ["propto"] = "∝", ["infty"] = "∞", ["partial"] = "∂", ["nabla"] = "∇",
        ["sum"] = "∑", ["prod"] = "∏", ["int"] = "∫", ["iint"] = "∬", ["iiint"] = "∭", ["oint"] = "∮",
        ["in"] = "∈", ["notin"] = "∉", ["ni"] = "∋", ["subset"] = "⊂", ["subseteq"] = "⊆",
        ["supset"] = "⊃", ["supseteq"] = "⊇", ["cup"] = "∪", ["cap"] = "∩",
        ["emptyset"] = "∅", ["varnothing"] = "∅", ["forall"] = "∀", ["exists"] = "∃", ["neg"] = "¬",
        ["land"] = "∧", ["lor"] = "∨", ["therefore"] = "∴", ["because"] = "∵",
        ["to"] = "→", ["rightarrow"] = "→", ["leftarrow"] = "←", ["leftrightarrow"] = "↔",
        ["Rightarrow"] = "⇒", ["Leftarrow"] = "⇐", ["Leftrightarrow"] = "⇔", ["implies"] = "⇒", ["iff"] = "⇔",
        ["mapsto"] = "↦", ["uparrow"] = "↑", ["downarrow"] = "↓",
        ["circ"] = "°", ["deg"] = "°", ["degree"] = "°", ["angle"] = "∠", ["perp"] = "⊥", ["parallel"] = "∥",
        ["triangle"] = "△", ["star"] = "★", ["ast"] = "∗", ["oplus"] = "⊕", ["otimes"] = "⊗",
        ["ldots"] = "…", ["cdots"] = "⋯", ["dots"] = "…", ["vdots"] = "⋮", ["ddots"] = "⋱",
        ["prime"] = "′", ["hbar"] = "ℏ", ["ell"] = "ℓ", ["Re"] = "ℜ", ["Im"] = "ℑ", ["aleph"] = "ℵ",
        ["langle"] = "⟨", ["rangle"] = "⟩", ["lceil"] = "⌈", ["rceil"] = "⌉", ["lfloor"] = "⌊", ["rfloor"] = "⌋",
        // Greek lowercase
        ["alpha"] = "α", ["beta"] = "β", ["gamma"] = "γ", ["delta"] = "δ", ["epsilon"] = "ε", ["varepsilon"] = "ε",
        ["zeta"] = "ζ", ["eta"] = "η", ["theta"] = "θ", ["vartheta"] = "ϑ", ["iota"] = "ι", ["kappa"] = "κ",
        ["lambda"] = "λ", ["mu"] = "μ", ["nu"] = "ν", ["xi"] = "ξ", ["pi"] = "π", ["varpi"] = "ϖ",
        ["rho"] = "ρ", ["varrho"] = "ϱ", ["sigma"] = "σ", ["varsigma"] = "ς", ["tau"] = "τ", ["upsilon"] = "υ",
        ["phi"] = "φ", ["varphi"] = "φ", ["chi"] = "χ", ["psi"] = "ψ", ["omega"] = "ω",
        // Greek uppercase
        ["Gamma"] = "Γ", ["Delta"] = "Δ", ["Theta"] = "Θ", ["Lambda"] = "Λ", ["Xi"] = "Ξ",
        ["Pi"] = "Π", ["Sigma"] = "Σ", ["Upsilon"] = "Υ", ["Phi"] = "Φ", ["Psi"] = "Ψ", ["Omega"] = "Ω",
        // Blackboard bold shortcuts
        ["R"] = "ℝ", ["N"] = "ℕ", ["Z"] = "ℤ", ["Q"] = "ℚ", ["C"] = "ℂ"
    };

    private static readonly HashSet<string> LatexFunctions = new(StringComparer.Ordinal)
    {
        "sin", "cos", "tan", "cot", "sec", "csc", "arcsin", "arccos", "arctan",
        "sinh", "cosh", "tanh", "log", "ln", "exp", "lim", "limsup", "liminf",
        "max", "min", "sup", "inf", "det", "gcd", "lcm", "mod", "arg", "deg", "dim", "ker", "Pr"
    };

    private static Span CreateInlineMathSpan(string tex, double baseFontSize, MarkdownPalette palette)
    {
        var span = new Span
        {
            FlowDirection = FlowDirection.LeftToRight,
            FontFamily = MathFont,
            FontSize = baseFontSize,
            Foreground = palette.MathText
        };
        // Unicode LRI (Left-to-Right Isolate) prevents Arabic RTL paragraphs from flipping equations.
        span.Inlines.Add(new Run("\u2066"));
        AppendMathInlines(span.Inlines, tex, baseFontSize, isDisplay: false, palette);
        span.Inlines.Add(new Run("\u2069"));
        return span;
    }

    private static void AppendMathInlines(InlineCollection target, string tex, double baseFontSize, bool isDisplay, MarkdownPalette palette)
    {
        if (string.IsNullOrWhiteSpace(tex)) return;

        int i = 0;
        int len = tex.Length;

        while (i < len)
        {
            char c = tex[i];

            // Collapse whitespace nicely
            if (char.IsWhiteSpace(c))
            {
                while (i < len && char.IsWhiteSpace(tex[i])) i++;
                target.Add(new Run(" "));
                continue;
            }

            // Grouping braces: render inner content directly (e.g. 1{,}000 -> 1,000)
            if (c == '{')
            {
                string group = ReadBracedGroup(tex, ref i);
                AppendMathInlines(target, group, baseFontSize, isDisplay, palette);
                continue;
            }

            if (c == '}')
            {
                i++;
                continue;
            }

            // Superscript ^ or Subscript _
            if (c is '^' or '_')
            {
                bool isSup = c == '^';
                i++;
                SkipWhitespace(tex, ref i);
                string arg = ReadMathArgument(tex, ref i);
                if (!string.IsNullOrEmpty(arg))
                {
                    if (isSup && (arg is @"\circ" or "circ"))
                    {
                        target.Add(new Run("°") { FontFamily = MathFont, FontSize = baseFontSize });
                    }
                    else
                    {
                        var scriptSpan = new Span
                        {
                            BaselineAlignment = isSup ? BaselineAlignment.Superscript : BaselineAlignment.Subscript,
                            FontFamily = MathFont,
                            FontSize = Math.Max(9.5, baseFontSize * 0.72),
                            Foreground = palette.MathText
                        };
                        AppendMathInlines(scriptSpan.Inlines, arg, Math.Max(9.5, baseFontSize * 0.72), isDisplay: false, palette);
                        target.Add(scriptSpan);
                    }
                }
                continue;
            }

            // LaTeX command \...
            if (c == '\\')
            {
                i++;
                if (i >= len) break;

                // Escaped single non-letter character
                if (!char.IsLetter(tex[i]))
                {
                    char sym = tex[i++];
                    switch (sym)
                    {
                        case '\\':
                            target.Add(new LineBreak());
                            break;
                        case ',':
                        case ';':
                        case ':':
                        case ' ':
                            target.Add(new Run(" "));
                            break;
                        case '!':
                            break;
                        case '%':
                        case '$':
                        case '{':
                        case '}':
                        case '_':
                        case '&':
                        case '#':
                            target.Add(new Run(sym.ToString()));
                            break;
                        case '|':
                            target.Add(new Run("‖"));
                            break;
                        default:
                            target.Add(new Run(sym.ToString()));
                            break;
                    }
                    continue;
                }

                int cmdStart = i;
                while (i < len && char.IsLetter(tex[i])) i++;
                string cmd = tex[cmdStart..i];

                // Sizing / layout delimiters to skip cleanly
                if (cmd is "left" or "right" or "big" or "Big" or "bigg" or "Bigg" or "displaystyle" or "textstyle" or "limits" or "nolimits")
                {
                    SkipWhitespace(tex, ref i);
                    if (i < len && tex[i] == '.') i++; // \left. or \right. invisible delimiter
                    continue;
                }

                if (cmd is "quad" or "qquad")
                {
                    target.Add(new Run(cmd == "qquad" ? "    " : "  "));
                    continue;
                }

                // Text / roman / bold / mathbb / mathcal
                if (cmd is "text" or "textrm" or "mathrm" or "operatorname" or "textbf" or "mathbf" or "boldsymbol" or "mathit" or "mathsf" or "mathtt" or "mathbb" or "mathcal")
                {
                    SkipWhitespace(tex, ref i);
                    string arg = ReadMathArgument(tex, ref i);
                    if (cmd == "mathbb" && LatexSymbols.TryGetValue(arg.Trim(), out string? bbSym))
                    {
                        target.Add(new Run(bbSym) { FontFamily = MathFont, FontSize = baseFontSize });
                    }
                    else if (cmd is "text" or "textrm" or "mathrm" or "operatorname")
                    {
                        target.Add(new Run(arg)
                        {
                            FontFamily = IsRtlText(arg) ? ArabicBodyFont : BodyFont,
                            FontSize = baseFontSize * 0.96,
                            FontStyle = FontStyles.Normal
                        });
                    }
                    else if (cmd is "textbf" or "mathbf" or "boldsymbol")
                    {
                        var boldSpan = new Span { FontWeight = FontWeights.Bold, FontFamily = MathFont, FontSize = baseFontSize };
                        AppendMathInlines(boldSpan.Inlines, arg, baseFontSize, isDisplay: false, palette);
                        target.Add(boldSpan);
                    }
                    else
                    {
                        AppendMathInlines(target, arg, baseFontSize, isDisplay: false, palette);
                    }
                    continue;
                }

                // Fractions: \frac{num}{den}, \dfrac, \tfrac
                if (cmd is "frac" or "dfrac" or "tfrac" or "cfrac")
                {
                    SkipWhitespace(tex, ref i);
                    string num = ReadMathArgument(tex, ref i);
                    SkipWhitespace(tex, ref i);
                    string den = ReadMathArgument(tex, ref i);
                    target.Add(CreateFractionInline(num, den, isDisplay ? baseFontSize * 0.9 : baseFontSize * 0.82, palette));
                    continue;
                }

                // Square / nth root: \sqrt[n]{x} or \sqrt{x}
                if (cmd == "sqrt")
                {
                    SkipWhitespace(tex, ref i);
                    string rootIndex = string.Empty;
                    if (i < len && tex[i] == '[')
                    {
                        i++;
                        int idxStart = i;
                        while (i < len && tex[i] != ']') i++;
                        rootIndex = tex[idxStart..i];
                        if (i < len && tex[i] == ']') i++;
                        SkipWhitespace(tex, ref i);
                    }
                    string radicand = ReadMathArgument(tex, ref i);
                    if (!string.IsNullOrEmpty(rootIndex))
                    {
                        target.Add(new Run(rootIndex)
                        {
                            BaselineAlignment = BaselineAlignment.Superscript,
                            FontFamily = MathFont,
                            FontSize = Math.Max(9, baseFontSize * 0.68)
                        });
                    }
                    target.Add(new Run("√(") { FontFamily = MathFont, FontSize = baseFontSize });
                    AppendMathInlines(target, radicand, baseFontSize, isDisplay: false, palette);
                    target.Add(new Run(")") { FontFamily = MathFont, FontSize = baseFontSize });
                    continue;
                }

                // Known math symbols & Greek letters
                if (LatexSymbols.TryGetValue(cmd, out string? symbol))
                {
                    bool padOp = cmd is "times" or "div" or "pm" or "mp" or "neq" or "ne" or "leq" or "le" or "geq" or "ge"
                        or "approx" or "equiv" or "to" or "rightarrow" or "leftarrow" or "Rightarrow" or "Leftarrow" or "Leftrightarrow" or "implies" or "iff";
                    target.Add(new Run(padOp ? $" {symbol} " : symbol) { FontFamily = MathFont, FontSize = baseFontSize });
                    continue;
                }

                // Standard functions (\sin, \cos, \log, \lim, etc.)
                if (LatexFunctions.Contains(cmd))
                {
                    target.Add(new Run(cmd)
                    {
                        FontFamily = MathFont,
                        FontSize = baseFontSize,
                        FontStyle = FontStyles.Normal
                    });
                    continue;
                }

                // Environment wrappers (\begin{...} / \end{...})
                if (cmd is "begin" or "end")
                {
                    SkipWhitespace(tex, ref i);
                    _ = ReadMathArgument(tex, ref i);
                    continue;
                }

                // Unknown command fallback: strip backslash so it stays readable
                target.Add(new Run(cmd) { FontFamily = MathFont, FontSize = baseFontSize });
                continue;
            }

            // Nice spacing around '='
            if (c == '=')
            {
                target.Add(new Run(" = ") { FontFamily = MathFont, FontSize = baseFontSize });
                i++;
                continue;
            }

            // Plain characters (numbers, variables, operators, punctuation)
            int start = i;
            while (i < len && tex[i] is not ('\\' or '{' or '}' or '^' or '_' or '=') && !char.IsWhiteSpace(tex[i]))
            {
                i++;
            }
            string plain = tex[start..i].Replace('-', '−');
            target.Add(new Run(plain) { FontFamily = MathFont, FontSize = baseFontSize });
        }
    }

    private static InlineUIContainer CreateFractionInline(string numTex, string denTex, double fontSize, MarkdownPalette palette)
    {
        var numBlock = new TextBlock
        {
            FlowDirection = FlowDirection.LeftToRight,
            HorizontalAlignment = HorizontalAlignment.Center,
            FontFamily = MathFont,
            FontSize = fontSize,
            Foreground = palette.MathText,
            Padding = new Thickness(3, 0, 3, 1)
        };
        AppendMathInlines(numBlock.Inlines, numTex, fontSize, isDisplay: false, palette);

        var denBlock = new TextBlock
        {
            FlowDirection = FlowDirection.LeftToRight,
            HorizontalAlignment = HorizontalAlignment.Center,
            FontFamily = MathFont,
            FontSize = fontSize,
            Foreground = palette.MathText,
            Padding = new Thickness(3, 1, 3, 0)
        };
        AppendMathInlines(denBlock.Inlines, denTex, fontSize, isDisplay: false, palette);

        var bar = new Border
        {
            Height = 1,
            Background = palette.MutedText,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(1, 0, 1, 0)
        };

        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            FlowDirection = FlowDirection.LeftToRight,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 0, 3, 0)
        };
        stack.Children.Add(numBlock);
        stack.Children.Add(bar);
        stack.Children.Add(denBlock);

        return new InlineUIContainer(stack)
        {
            BaselineAlignment = BaselineAlignment.Center
        };
    }

    private static void SkipWhitespace(string s, ref int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
    }

    private static string ReadBracedGroup(string s, ref int i)
    {
        if (i >= s.Length || s[i] != '{') return string.Empty;
        i++; // skip '{'
        int start = i;
        int depth = 1;
        while (i < s.Length && depth > 0)
        {
            if (s[i] == '\\' && i + 1 < s.Length)
            {
                i += 2;
                continue;
            }
            if (s[i] == '{') depth++;
            else if (s[i] == '}') depth--;
            if (depth > 0) i++;
        }
        string content = s[start..i];
        if (i < s.Length && s[i] == '}') i++;
        return content;
    }

    private static string ReadMathArgument(string s, ref int i)
    {
        if (i >= s.Length) return string.Empty;
        if (s[i] == '{') return ReadBracedGroup(s, ref i);
        if (s[i] == '\\')
        {
            int start = i++;
            while (i < s.Length && char.IsLetter(s[i])) i++;
            return s[start..i];
        }
        return s[i++].ToString();
    }
}
