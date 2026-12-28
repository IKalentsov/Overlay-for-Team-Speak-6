using System.Diagnostics;
using System.Runtime.InteropServices;
using OverlayForTS6.Core.Updates;

namespace OverlayForTS6.App;

internal static class UpdateDialog
{
    private const string Cleanup = """
        1. Выйдите из оверлея через «Выход» в трее. Скачайте новый OverlayForTS6.exe в отдельную папку.
        2. Сохраните копию overlay.json. Удаление файла сбросит настройки и ключ Remote Apps.
        3. После проверки новой версии удалите только старый OverlayForTS6.exe, overlay.json, overlay.log, overlay.log.old и остатки обновления OverlayForTS6.exe.<GUID>.download и .previous. Файл .previous можно переименовать обратно в OverlayForTS6.exe для восстановления.
        4. При необходимости удалите старый %LOCALAPPDATA%\OverlayForTS6\next-check и остатки распаковки в %TEMP%\.net\OverlayForTS6. Общий кэш затрагивает другие копии.

        Не удаляйте папку установки целиком, чужие файлы, %TEMP% или .net.
        """;

    public static bool ConfirmReset(string fields) =>
        MessageBox(0, $"Обновление сбросит следующие настройки к значениям по умолчанию:\n\n{fields}\n\n" +
            "Остальные настройки сохранятся. После установки старые значения будут удалены.\n\n" +
            "Нажмите ОК для обновления или «Отмена», чтобы остаться на текущей версии.",
            "Сброс настроек при обновлении", 0x131) == 1; // OK/Cancel, предупреждение, по умолчанию отмена

    public static unsafe void Show(ReleaseResult release, Exception error)
    {
        var reason = error switch
        {
            UnauthorizedAccessException => "Нет прав на запись в папку оверлея.",
            IOException io when (io.HResult & 0xffff) == 32 => "Файл занят. Закройте другие копии оверлея и повторите попытку.",
            OperationCanceledException => "Истекло время загрузки.",
            HttpRequestException => "Не удалось скачать файл. " + error.Message,
            _ => error.Message
        };
        const string title = "Не удалось обновить оверлей";
        fixed (char* caption = title, text = reason, download = "Скачать вручную", clean = "Чистая переустановка")
        {
            Button* buttons = stackalloc Button[] { new(100, download), new(101, clean) };
            var config = new Config
            {
                Size = sizeof(Config), Title = caption, Instruction = caption, Content = text,
                ButtonCount = 2, Buttons = buttons, CommonButtons = 8 // Отмена
            };
            while (TaskDialogIndirect(ref config, out int choice, 0, 0) == 0)
            {
                if (choice == 101)
                {
                    MessageBox(0, Cleanup, "Чистая переустановка", 0x30);
                    continue;
                }
                if (choice == 100)
                {
                    try { Process.Start(new ProcessStartInfo(release.Page) { UseShellExecute = true })?.Dispose(); }
                    catch (Exception) { MessageBox(0, release.Page, "Откройте ссылку в браузере", 0); }
                }
                return;
            }
            MessageBox(0, reason + "\n" + release.Page + "\n\n" + Cleanup, title, 0x30);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private unsafe struct Button(int id, char* text)
    {
        public int Id = id;
        public char* Text = text;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private unsafe struct Config
    {
        public int Size;
        public nint Parent, Instance;
        public int Flags, CommonButtons;
        public char* Title;
        public nint Icon;
        public char* Instruction, Content;
        public int ButtonCount;
        public Button* Buttons;
        public int DefaultButton, RadioCount;
        public nint Radios;
        public int DefaultRadio;
        public nint Verification, Expanded, Expand, Collapse, FooterIcon, Footer, Callback, Data;
        public int Width;
    }

    [DllImport("comctl32", ExactSpelling = true)]
    private static extern int TaskDialogIndirect(ref Config config, out int button, nint radio, nint verification);

    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(nint owner, string text, string title, int flags);
}
