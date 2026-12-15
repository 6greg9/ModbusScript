using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;

namespace ModScript.Ui.Editor;

/// <summary>
/// 大括號自動補上：在程式碼裡打 <c>{</c> 時自動補上 <c>}</c>，游標留在中間。
/// <list type="bullet">
/// <item>在 <c>{▌}</c> 中間按 Enter：<c>}</c> 移到下一行，中間空一行並多縮排一層。</item>
/// <item>自動補上的 <c>}</c> 前面再打 <c>}</c>：直接跳過，不會變成兩個。</item>
/// <item>在 <c>{▌}</c> 中間按 Backspace：自動補上的 <c>}</c> 一起刪掉。</item>
/// </list>
/// 字串（含插值）與註解裡不補；後面緊接著文字時不補（例如在既有的名稱前面打 <c>{</c>）。
/// </summary>
internal sealed class BraceCompletion
{
    private readonly TextArea _textArea;
    private readonly List<TextAnchor> _autoClosed = new();   // 自動補上的 }（位置會跟著文字移動）

    public BraceCompletion(TextArea textArea)
    {
        _textArea = textArea;
        textArea.TextEntering += OnTextEntering;
        textArea.TextEntered += OnTextEntered;
        textArea.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        textArea.DocumentChanged += (_, _) => _autoClosed.Clear();
    }

    /// <summary>補全清單開著時不處理 Enter（交給清單）。</summary>
    public Func<bool> CompletionOpen { get; init; } = () => false;

    private TextDocument Doc => _textArea.Document;
    private int Caret => _textArea.Caret.Offset;
    private char CharAt(int offset) => offset >= 0 && offset < Doc.TextLength ? Doc.GetCharAt(offset) : '\0';

    /// <summary>offset 位置的 } 是自動補上的。</summary>
    private bool IsAutoClosed(int offset)
    {
        _autoClosed.RemoveAll(a => a.IsDeleted || CharAt(a.Offset) != '}');
        return _autoClosed.Any(a => a.Offset == offset);
    }

    private void Forget(int offset) => _autoClosed.RemoveAll(a => a.IsDeleted || a.Offset == offset);

    private void OnTextEntering(object? sender, TextInputEventArgs e)
    {
        // 自動補上的 } 前面打 }：跳過它
        if (e.Text == "}" && _textArea.Selection.IsEmpty && CharAt(Caret) == '}' && IsAutoClosed(Caret))
        {
            Forget(Caret);
            _textArea.Caret.Offset = Caret + 1;
            e.Handled = true;
        }
    }

    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (e.Text != "{" || !_textArea.Selection.IsEmpty) return;
        int caret = Caret;
        var line = Doc.GetLineByOffset(caret);
        if (!IsCode(Doc.GetText(line.Offset, caret - 1 - line.Offset))) return;   // { 之前在字串或註解裡
        var next = CharAt(caret);
        if (!(caret == line.EndOffset || char.IsWhiteSpace(next) || next is '}' or ')' or ']')) return;

        Doc.UndoStack.StartContinuedUndoGroup();   // 和剛打的 { 同一次 Ctrl+Z
        try { Doc.Insert(caret, "}", AnchorMovementType.BeforeInsertion); }
        finally { Doc.UndoStack.EndUndoGroup(); }
        var anchor = Doc.CreateAnchor(caret);
        anchor.MovementType = AnchorMovementType.AfterInsertion;
        _autoClosed.Add(anchor);
        _textArea.Caret.Offset = caret;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_textArea.IsReadOnly || e.KeyModifiers != KeyModifiers.None || !_textArea.Selection.IsEmpty) return;
        int caret = Caret;
        if (CharAt(caret - 1) != '{' || CharAt(caret) != '}') return;

        if (e.Key == Key.Enter && !CompletionOpen())
        {
            // {▌} → {\n    ▌\n}
            var line = Doc.GetLineByOffset(caret);
            var indent = TextUtilities.GetLeadingWhitespace(Doc, line);
            var indentText = Doc.GetText(indent);
            var newline = TextUtilities.GetNewLineFromDocument(Doc, line.LineNumber);
            var inner = newline + indentText + _textArea.Options.IndentationString;
            Doc.Insert(caret, inner + newline + indentText);
            _textArea.Caret.Offset = caret + inner.Length;
            e.Handled = true;
        }
        else if (e.Key == Key.Back && IsAutoClosed(caret))
        {
            Forget(caret);
            Doc.Remove(caret - 1, 2);
            e.Handled = true;
        }
    }

    /// <summary>一行從開頭到某處的文字：結尾是否在程式碼裡（不在字串、註解裡）。字串不能跨行。</summary>
    internal static bool IsCode(string lineBeforeCaret)
    {
        bool inString = false;
        for (int i = 0; i < lineBeforeCaret.Length; i++)
        {
            char c = lineBeforeCaret[i];
            if (inString)
            {
                if (c == '\\') i++;
                else if (c == '"') inString = false;
            }
            else if (c == '"') inString = true;
            else if (c == '#' || (c == '/' && i + 1 < lineBeforeCaret.Length && lineBeforeCaret[i + 1] == '/')) return false;
        }
        return !inString;
    }
}
