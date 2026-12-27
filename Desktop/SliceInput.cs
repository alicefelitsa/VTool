using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    // Allow incomplete edits such as "1." and "10," until the user submits.
    static bool CanEditSlice(Slice slice, string text)
    {
        if (slice == Slice.Count) return text.All(char.IsAsciiDigit);
        if (slice == Slice.Size) return Regex.IsMatch(text, @"\A[0-9]*\.?[0-9]*\z");
        if (slice != Slice.Times && text.IndexOfAny([',','，']) >= 0) return false;
        return text.Split(',', '，').All(part =>
            Regex.IsMatch(part.Trim(' '), @"\A(?:[0-9]+:){0,2}[0-9]*\.?[0-9]*\z"));
    }

    void SetupSliceInput(TextBox box)
    {
        System.Windows.Input.InputMethod.SetIsInputMethodEnabled(box, false);
        bool Accept(string input)
        {
            string next = box.Text.Remove(box.SelectionStart, box.SelectionLength).Insert(box.SelectionStart, input);
            return CanEditSlice(SelectedSlice, next);
        }
        box.PreviewTextInput += (_, e) => e.Handled = !Accept(e.Text);
        DataObject.AddPastingHandler(box, (_, e) =>
        {
            if (e.DataObject.GetData(DataFormats.UnicodeText) is not string text || !Accept(text))
                e.CancelCommand();
            else e.FormatToApply = DataFormats.UnicodeText;
        });
        // Direct text replacements can bypass both preview input and paste events.
        string previous = box.Text;
        box.TextChanged += (_, e) =>
        {
            if (box.Text.Any(c => !char.IsAsciiDigit(c) && c is not ('.' or ':' or ',' or '，' or ' ')))
            {
                int offset = e.Changes.FirstOrDefault()?.Offset ?? previous.Length;
                box.Text = previous;
                box.CaretIndex = Math.Min(offset, previous.Length);
                return;
            }
            previous = box.Text;
            ShowIt(SliceError, false);
        };
    }

    bool ValidateSliceInput()
    {
        var slice = SelectedSlice;
        if (slice == Slice.Chapter) return true;
        var field = IsHls ? HlsSeconds : Parameter;
        string text = field.Text;
        bool Reject(string message)
        {
            SliceError.Text = message;
            ShowIt(SliceError, true);
            field.Focus();
            field.SelectAll();
            SliceError.BringIntoView();
            return false;
        }
        if (slice == Slice.Count)
            return (CanEditSlice(slice, text) && int.TryParse(text, out int count) && count is >= 2 and <= 10000)
                || Reject("请输入 2 到 10000 之间的整数。");

        string hint = slice switch
        {
            Slice.Size => "每段大小须大于 0 MB。",
            Slice.Times => "切点须大于 0 并依次递增，用逗号分隔。",
            _ => "请输入大于 0 的时长，例如 6 或 2.5 秒。"
        };
        if (!CanEditSlice(slice, text)) return Reject(hint);
        double previous = 0;
        foreach (var part in text.Split(',', '，'))
        {
            double value;
            if (part.Contains(':'))
            {
                if (!TimeSpan.TryParse(part, CultureInfo.InvariantCulture, out var time)) return Reject(hint);
                value = time.TotalSeconds;
            }
            else if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return Reject(hint);
            if (!double.IsFinite(value) || value <= previous) return Reject(hint);
            previous = value;
        }
        if (slice == Slice.Times && JobInputs().Any(a => previous >= a.Source.Duration))
            return Reject("最后一个切点须小于每个选中素材的时长。");
        return true;
    }
}
