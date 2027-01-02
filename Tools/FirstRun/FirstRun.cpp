// Optional ZIP entry point. This executable must start on a machine without a CLR.
#define WIN32_LEAN_AND_MEAN
#define UNICODE
#define _UNICODE
#define _WIN32_WINNT 0x0601
#include <windows.h>
#include <dwmapi.h>
#include "Resources.h"
#include <shellapi.h>
#include <string>


namespace
{
    constexpr auto product = L"KOMPAS Engineering Tools";
    constexpr auto program = L"KompasDrawingTools.exe";
    constexpr auto runtimePage = L"https://dotnet.microsoft.com/ru-ru/download/dotnet-framework/net48";
    constexpr auto full = L"SOFTWARE\\Microsoft\\NET Framework Setup\\NDP\\v4\\Full";
    constexpr DWORD minimum = 528040; // Same lower bound as FrameworkCheck.Supported.
    enum class Runtime { Unknown, Missing, Ready };

    constexpr Runtime classify(LSTATUS status, DWORD release)
    {
        if (status == ERROR_FILE_NOT_FOUND || status == ERROR_PATH_NOT_FOUND) return Runtime::Missing;
        if (status != ERROR_SUCCESS) return Runtime::Unknown;
        return release >= minimum ? Runtime::Ready : Runtime::Missing;
    }

    static_assert(classify(ERROR_FILE_NOT_FOUND, 0) == Runtime::Missing);
    static_assert(classify(ERROR_ACCESS_DENIED, 0) == Runtime::Unknown);
    static_assert(classify(ERROR_SUCCESS, 528039) == Runtime::Missing);
    static_assert(classify(ERROR_SUCCESS, 528040) == Runtime::Ready);
    static_assert(classify(ERROR_SUCCESS, 533320) == Runtime::Ready);

    Runtime framework(DWORD& value)
    {
        value = 0;
        auto read = [&](DWORD view)
        {
            HKEY key{};
            auto result = RegOpenKeyExW(HKEY_LOCAL_MACHINE, full, 0, KEY_QUERY_VALUE | view, &key);
            if (result != ERROR_SUCCESS) return result;
            DWORD size = sizeof value;
            result = RegGetValueW(key, nullptr, L"Release", RRF_RT_REG_DWORD, nullptr, &value, &size);
            RegCloseKey(key);
            return result;
        };
        auto status = read(KEY_WOW64_32KEY);
        if (status == ERROR_SUCCESS && value) return classify(status, value);
        const auto first = classify(status, value);
        status = read(KEY_WOW64_64KEY);
        if (status == ERROR_SUCCESS && value) return classify(status, value);
        return first == Runtime::Unknown ? first : classify(status, value);
    }

    // Native controls keep keyboard navigation and accessible names even on
    // a machine that cannot load WinForms. No CAD or network calls here.
    struct RuntimeDialog
    {
        enum class Page { Problem, Steps, List };
        Page page = Page::Problem;
        DWORD release{};
        bool high = false, dark = false;
        HFONT heading{}, bold{};
        HBRUSH surface{}, card{};
        COLORREF background{}, input{}, ink{}, muted{}, accent{}, onAccent{}, border{}, danger{};

        ~RuntimeDialog()
        {
            DeleteObject(heading);
            DeleteObject(bold);
            DeleteObject(surface);
            DeleteObject(card);
        }
        void init(HWND window)
        {
            HIGHCONTRASTW contrast{};
            contrast.cbSize = sizeof contrast;
            high = SystemParametersInfoW(SPI_GETHIGHCONTRAST, sizeof contrast, &contrast, 0)
                && (contrast.dwFlags & HCF_HIGHCONTRASTON);
            DWORD light = 1, size = sizeof light;
            RegGetValueW(HKEY_CURRENT_USER, L"Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize",
                L"AppsUseLightTheme", RRF_RT_REG_DWORD, nullptr, &light, &size);
            dark = !high && !light;
            BOOL title = dark;
            DwmSetWindowAttribute(window, 20, &title, sizeof title);
            auto color = [&](COLORREF day, COLORREF night, int system)
            {
                return high ? GetSysColor(system) : dark ? night : day;
            };
            background = color(RGB(255,255,255), RGB(37,38,41), COLOR_WINDOW);
            input = color(RGB(239,243,247), RGB(52,56,63), COLOR_BTNFACE);
            ink = color(RGB(23,35,49), RGB(241,243,247), COLOR_WINDOWTEXT);
            muted = color(RGB(82,99,118), RGB(186,196,207), COLOR_BTNTEXT);
            accent = color(RGB(8,104,188), RGB(24,106,187), COLOR_HIGHLIGHT);
            onAccent = high ? GetSysColor(COLOR_HIGHLIGHTTEXT) : RGB(255,255,255);
            border = color(RGB(192,202,213), RGB(85,94,103), COLOR_WINDOWFRAME);
            danger = color(RGB(164,38,44), RGB(255,153,164), COLOR_WINDOWTEXT);
            surface = CreateSolidBrush(background);
            card = CreateSolidBrush(input);
            SendMessageW(window, WM_SETICON, ICON_SMALL, reinterpret_cast<LPARAM>(
                LoadIconW(GetModuleHandleW(nullptr), MAKEINTRESOURCEW(1))));
            LOGFONTW font{};
            GetObjectW(reinterpret_cast<HFONT>(SendMessageW(window, WM_GETFONT, 0, 0)), sizeof font, &font);
            font.lfWeight = FW_SEMIBOLD;
            bold = CreateFontIndirectW(&font);
            font.lfHeight = MulDiv(font.lfHeight, 13, 9);
            heading = CreateFontIndirectW(&font);
            SendDlgItemMessageW(window, IDC_HEADING, WM_SETFONT, reinterpret_cast<WPARAM>(heading), FALSE);
            SendDlgItemMessageW(window, IDC_SUBJECT, WM_SETFONT, reinterpret_cast<WPARAM>(bold), FALSE);
        }

        void show(HWND window, Page next, bool retry = false)
        {
            page = next;
            const bool main = page == Page::Problem;
            const bool steps = page == Page::Steps;
            const auto version = release >= 461808 ? L"Установлена версия 4.7.2" :
                release >= 461308 ? L"Установлена версия 4.7.1" :
                release >= 460798 ? L"Установлена версия 4.7" :
                release ? L"Установлена версия ниже 4.7" : L"Версия 4.8 не найдена";
            SetDlgItemTextW(window, IDC_HEADING, steps ? L"Установка .NET Framework 4.8" :
                !main ? L"Результаты проверки" : release ? L"Обновите .NET Framework" :
                L"Для запуска нужен .NET Framework");
            SetDlgItemTextW(window, IDC_SUMMARY, retry ?
                L"Версия 4.8 или новее пока не найдена. Завершите установку. Если Windows просит перезагрузку, перезагрузите компьютер." :
                L"Установите среду выполнения с сайта Microsoft. Затем вернитесь в это окно и нажмите «Проверить снова».");
            SetDlgItemTextW(window, IDC_DETAIL, version);
            std::wstring list = L"Windows x64   ·   Подходит\r\n\r\nMicrosoft .NET Framework   ·   ";
            list += version;
            list += L"\r\n\r\nПосле установки .NET программа проверит КОМПАС-3D v23, интерфейсы API 5 и API 7 и конвертер чертежей в PDF.";
            SetDlgItemTextW(window, IDC_EXPLAIN, steps ?
                L"1. Откройте сайт Microsoft.\r\n\r\n2. Скачайте .NET Framework 4.8 Runtime и запустите установщик.\r\n\r\n3. Повторите проверку. Если Windows попросит перезагрузку, выполните её и откройте программу заново." : list.c_str());
            SetDlgItemTextW(window, IDC_MORE, main ? L"Все компоненты" : L"Назад");
            for (int id : { IDC_SUMMARY, IDC_SUBJECT, IDC_DETAIL, IDC_HELP_LINK })
                ShowWindow(GetDlgItem(window, id), main ? SW_SHOW : SW_HIDE);
            ShowWindow(GetDlgItem(window, IDC_EXPLAIN), main ? SW_HIDE : SW_SHOW);
            ShowWindow(GetDlgItem(window, IDC_WEBSITE), steps ? SW_SHOW : SW_HIDE);
            InvalidateRect(window, nullptr, TRUE);
            SendMessageW(window, WM_NEXTDLGCTL, reinterpret_cast<WPARAM>(
                GetDlgItem(window, main ? IDCANCEL : IDC_MORE)), TRUE);
        }

        void block(HDC dc, RECT r, COLORREF fill, COLORREF line)
        {
            auto brush = SelectObject(dc, GetStockObject(DC_BRUSH));
            auto pen = SelectObject(dc, GetStockObject(DC_PEN));
            SetDCBrushColor(dc, fill);
            SetDCPenColor(dc, line);
            int radius = MulDiv(10, GetDeviceCaps(dc, LOGPIXELSX), 96);
            RoundRect(dc, r.left, r.top, r.right, r.bottom, radius, radius);
            SelectObject(dc, brush);
            SelectObject(dc, pen);
        }

        void paint(HWND window, HDC dc)
        {
            RECT bounds{};
            GetClientRect(window, &bounds);
            FillRect(dc, &bounds, surface);
            RECT sign{14, 13, 27, 25};
            MapDialogRect(window, &sign);
            int weight = MulDiv(2, GetDeviceCaps(dc, LOGPIXELSX), 96);
            auto pen = CreatePen(PS_SOLID, weight, page == Page::Problem ? danger : muted);
            auto previous = SelectObject(dc, pen);
            auto brush = SelectObject(dc, surface);
            Ellipse(dc, sign.left, sign.top, sign.right, sign.bottom);
            int x = (sign.left + sign.right)/2, y = (sign.top + sign.bottom)/2;
            MoveToEx(dc, x, y - weight * 3, nullptr); LineTo(dc, x, y + weight/2);
            MoveToEx(dc, x, y + weight * 2, nullptr); LineTo(dc, x, y + weight * 3);
            SelectObject(dc, previous);
            SelectObject(dc, brush);
            DeleteObject(pen);
            if (page == Page::Problem)
            {
                RECT box{14, 76, 326, 123};
                MapDialogRect(window, &box);
                block(dc, box, input, border);
            }
            RECT line{0, 135, 340, 136};
            MapDialogRect(window, &line);
            line.bottom = line.top + 1;
            SetDCBrushColor(dc, border);
            FillRect(dc, &line, static_cast<HBRUSH>(GetStockObject(DC_BRUSH)));
        }

        void button(const DRAWITEMSTRUCT& item)
        {
            bool active = item.CtlID == IDC_HELP_LINK || item.CtlID == IDC_WEBSITE ||
                (item.itemState & ODS_SELECTED);
            auto dc = item.hDC;
            auto rect = item.rcItem;
            FillRect(dc, &rect, item.CtlID == IDC_HELP_LINK ? card : surface);
            block(dc, rect, active ? accent : input, active ? accent : border);
            SetBkMode(dc, TRANSPARENT);
            SetTextColor(dc, active ? onAccent : high ? GetSysColor(COLOR_BTNTEXT) : ink);
            wchar_t text[128]{};
            GetWindowTextW(item.hwndItem, text, ARRAYSIZE(text));
            DrawTextW(dc, text, -1, &rect, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
            if ((item.itemState & ODS_FOCUS) && !(item.itemState & ODS_NOFOCUSRECT))
            {
                InflateRect(&rect, -3, -3);
                DrawFocusRect(dc, &rect);
            }
        }

        static INT_PTR CALLBACK process(HWND window, UINT message, WPARAM w, LPARAM l)
        {
            if (message == WM_INITDIALOG)
            {
                SetWindowLongPtrW(window, DWLP_USER, l);
                auto self = reinterpret_cast<RuntimeDialog*>(l);
                self->init(window);
                self->show(window, Page::Problem);
                return FALSE;
            }
            auto self = reinterpret_cast<RuntimeDialog*>(GetWindowLongPtrW(window, DWLP_USER));
            if (!self) return FALSE;
            switch (message)
            {
            case WM_ERASEBKGND:
                self->paint(window, reinterpret_cast<HDC>(w));
                return TRUE;
            case WM_CTLCOLORSTATIC:
            {
                int id = GetDlgCtrlID(reinterpret_cast<HWND>(l));
                auto dc = reinterpret_cast<HDC>(w);
                SetBkMode(dc, TRANSPARENT);
                SetTextColor(dc, id == IDC_DETAIL ? self->muted : self->ink);
                return reinterpret_cast<INT_PTR>(id == IDC_SUBJECT || id == IDC_DETAIL ? self->card : self->surface);
            }
            case WM_DRAWITEM:
                self->button(*reinterpret_cast<DRAWITEMSTRUCT*>(l));
                return TRUE;
            case WM_CLOSE:
                EndDialog(window, IDCANCEL);
                return TRUE;
            case WM_COMMAND:
                switch (LOWORD(w))
                {
                case IDOK:
                    if (auto focused=GetFocus(); focused && GetParent(focused)==window &&
                        GetDlgCtrlID(focused)!=IDOK)
                        SendMessageW(focused, BM_CLICK, 0, 0);
                    return TRUE;
                case IDCANCEL:
                    if (l || self->page == Page::Problem) EndDialog(window, IDCANCEL);
                    else self->show(window, Page::Problem);
                    return TRUE;
                case IDC_MORE:
                    self->show(window, self->page == Page::Problem ? Page::List : Page::Problem);
                    return TRUE;
                case IDC_HELP_LINK:
                    self->show(window, Page::Steps);
                    return TRUE;
                case IDC_WEBSITE:
                    if (reinterpret_cast<INT_PTR>(ShellExecuteW(window, L"open", runtimePage,
                        nullptr, nullptr, SW_SHOWNORMAL)) <= 32)
                        MessageBoxW(window, runtimePage, L"Откройте в браузере", MB_OK | MB_ICONINFORMATION);
                    return TRUE;
                case IDRETRY:
                    if (framework(self->release) == Runtime::Missing) self->show(window, Page::Problem, true);
                    else EndDialog(window, IDRETRY);
                    return TRUE;
                }
            }
            return FALSE;
        }
    };

    bool checkRuntime()
    {
        for (;;)
        {
            RuntimeDialog window;
            auto status = framework(window.release);
            if (status == Runtime::Ready) return true;
            if (status == Runtime::Unknown)
                return MessageBoxW(nullptr,
                    L"Windows не предоставила сведения об установке .NET Framework.\r\n"
                    L"Если версия 4.8 или новее уже установлена, можно продолжить.\r\n\r\nЗапустить программу?",
                    product, MB_YESNO | MB_DEFBUTTON2 | MB_ICONWARNING) == IDYES;
            const auto result = DialogBoxParamW(GetModuleHandleW(nullptr), MAKEINTRESOURCEW(IDD_RUNTIME),
                nullptr, RuntimeDialog::process, reinterpret_cast<LPARAM>(&window));
            if (result == -1) MessageBoxW(nullptr,
                L"Для запуска установите .NET Framework 4.8 Runtime с сайта Microsoft.",
                product, MB_OK | MB_ICONWARNING);
            if (result != IDRETRY) return false;
        }
    }

    bool launch()
    {
        std::wstring path(32768, L'\0');
        auto length = GetModuleFileNameW(nullptr, path.data(), static_cast<DWORD>(path.size()));
        if (!length || length >= path.size()) return false;
        path.resize(length);
        auto slash = path.rfind(L'\\');
        if (slash == std::wstring::npos || _wcsicmp(path.c_str() + slash + 1, program) == 0) return false;
        // Use the adjacent EXE, never the current directory, PATH or an argument.
        path.resize(slash + 1);
        std::wstring app = path + program;
        std::wstring command = L"\"" + app + L"\"";
        STARTUPINFOW startup{};
        startup.cb = sizeof startup;
        PROCESS_INFORMATION child{};
        if (!CreateProcessW(app.c_str(), command.data(), nullptr, nullptr, FALSE,
                0, nullptr, path.c_str(), &startup, &child)) return false;
        CloseHandle(child.hThread);
        CloseHandle(child.hProcess);
        return true;
    }
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int)
{
    SetProcessDPIAware();
    SYSTEM_INFO info{};
    GetNativeSystemInfo(&info);
    if (info.wProcessorArchitecture != PROCESSOR_ARCHITECTURE_AMD64)
    {
        MessageBoxW(nullptr, L"Для запуска программы нужна 64-разрядная Windows x64.",
            product, MB_OK | MB_ICONWARNING);
        return 1;
    }
    if (!checkRuntime()) return 1;
    if (launch()) return 0;
    MessageBoxW(nullptr, L"Не удалось открыть KompasDrawingTools.exe.\r\n\r\n"
        L"Распакуйте оба файла из архива в одну папку и проверьте, что программа сохранила исходное имя.",
        product, MB_OK | MB_ICONWARNING);
    return 1;
}
