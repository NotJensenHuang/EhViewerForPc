namespace EhViewerForPc.Controls;

public sealed partial class MangaTranslationOverlay
{
    // 先限定在中文全角方格，不拆分数字、拉丁单词、变体选择符、组合字符或用户显式换行。
    private static bool CanSetInColumns(string text)
    {
        if (text.Length < 2) return false;
        foreach (char c in text)
        {
            if (c is >= '\u3400' and <= '\u9fff' or '々' or '〇') continue;
            if (!"「」『』“”‘’（）《》【】，。！？、：；…—,.!?".Contains(c)) return false;
        }
        return true;
    }

    // 列从右向左。把同一高度的字排成一行交给现有的字形管线，避免逐字创建或绘制控件。
    internal static string? ArrangeColumns(string text, int columns, int rows)
    {
        if (rows < 2 || columns < 1 || columns > text.Length || columns * rows < text.Length ||
            text.Length > MaximumTextElements || !CanSetInColumns(text)) return null;
        Span<int> offsets = stackalloc int[columns + 1];
        offsets[0] = 0;
        int height = 0;
        for (int column = 0; column < columns; column++)
        {
            int start = offsets[column];
            int remaining = columns - column;
            int end = start + (text.Length - start + remaining - 1) / remaining;
            int min = Math.Max(start + 1, text.Length - (remaining - 1) * rows);
            int max = Math.Min(start + rows, text.Length - remaining + 1);
            if (end < min || end > max) return null;
            // 避免行首句末标点、行尾左引号以及拆开成对省略号。
            int split = end;
            while (split <= max && !CanBreak(text, split)) split++;
            if (split > max)
            {
                split = end - 1;
                while (split >= min && !CanBreak(text, split)) split--;
                if (split < min) return null;
            }
            offsets[column + 1] = split;
            height = Math.Max(height, split - start);
        }

        int capacity = (columns + 1) * height;
        if (capacity > MaximumTextElements * 2) return null;
        Span<char> lines = stackalloc char[capacity];
        int length = 0;
        for (int row = 0; row < height; row++)
        {
            if (row != 0) lines[length++] = '\n';
            for (int column = columns - 1; column >= 0; column--)
            {
                int index = offsets[column] + row;
                lines[length++] = index < offsets[column + 1] ? Vertical(text[index]) : '\u3000';
            }
        }
        return new string(lines[..length]);

        static bool CanBreak(string text, int index) =>
            index == text.Length || (!"「『“‘（《【".Contains(text[index - 1]) &&
                !"」』”’）》】，。！？、：；,.!?".Contains(text[index]) &&
                !(text[index] is '…' or '—' && text[index - 1] == text[index]));

        static char Vertical(char c) => c switch
        {
            '，' or ',' => '︐', '、' => '︑', '。' or '.' => '︒', '：' => '︓', '；' => '︔',
            '！' or '!' => '︕', '？' or '?' => '︖', '…' => '︙', '—' => '︱',
            '（' => '︵', '）' => '︶', '《' => '︽', '》' => '︾', '【' => '︻', '】' => '︼',
            '「' or '“' => '﹁', '」' or '”' => '﹂', '『' or '‘' => '﹃', '』' or '’' => '﹄',
            _ => c,
        };
    }
}
