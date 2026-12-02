using DeskMate.Core.Models;

namespace DeskMate.App.Localization;

/// <summary>
/// Lightweight bilingual (Vietnamese / English) string provider for Tray, Bubbles, and Fluent UI.
/// </summary>
public static class Localizer
{
    private static readonly string AppVersionTag = ResolveVersionTag();

    private static string ResolveVersionTag()
    {
        Version? v = typeof(Localizer).Assembly.GetName().Version;
        return v is null ? "v1.0.0" : $"v{v.Major}.{v.Minor}.{v.Build}";
    }

    public static string Get(AppLanguage lang, string key)
    {
        if (key == "FooterNote")
        {
            return $"DeskMate {AppVersionTag} • MIT License • 100% Offline";
        }

        return lang == AppLanguage.En ? GetEn(key) : GetVi(key);
    }

    private static string GetVi(string key) => key switch
    {
        "AppTitle" => "DeskMate — Bảng điều khiển",
        "AppSubtitle" => "Nhân vật ảo nhẹ & offline cho Windows",
        "NavCharacters" => "Nhân vật",
        "NavBehavior" => "Hành vi & Nghỉ ngơi",
        "NavDisplay" => "Hiển thị & Hệ thống",
        "NavDiagnostics" => "Chẩn đoán",
        "TrayCharacter" => "Đổi nhân vật",
        "TrayModeFree" => "Chế độ: Tự do di chuyển",
        "TrayModePinned" => "Chế độ: Ghim tại chỗ",
        "TrayClickThrough" => "Xuyên chuột (Click-Through)",
        "TrayBreakEnabled" => "Nhắc nghỉ ngơi",
        "TrayTestBreak" => "Thử nhắc nghỉ ngay",
        "TraySummon" => "Đưa về giữa màn hình",
        "TraySettings" => "Cài đặt & Thư viện...",
        "TrayExit" => "Thoát DeskMate",
        "BubbleDone" => "Đã nghỉ",
        "BubbleSnooze" => "Hoãn 5 phút",
        "CharsHeader" => "Thư viện nhân vật",
        "CharsDesc" => "Chọn nhân vật hiển thị hoặc mở thư mục để thêm bộ sprite tùy chỉnh của riêng bạn.",
        "BtnApply" => "Đang dùng",
        "BtnSelect" => "Chọn nhân vật",
        "BtnOpenCharsFolder" => "Mở thư mục characters",
        "BtnReloadPacks" => "Tải lại danh sách",
        "StatesLabel" => "trạng thái",
        "BehaviorHeader" => "Hành vi & Nhắc nghỉ ngơi",
        "BehaviorDesc" => "Tùy chỉnh cách di chuyển, vật lý rơi và lịch nhắc nghỉ ngơi không làm phiền.",
        "ModeLabel" => "Chế độ vị trí",
        "ModeFreeDesc" => "Tự đi lại dọc mép Taskbar, ngồi nghỉ, ngủ & làm động tác",
        "ModePinnedDesc" => "Đứng yên tại vị trí bạn kéo tới (vẫn tương tác & đổi biểu cảm)",
        "WalkSpeedLabel" => "Tốc độ di chuyển",
        "ActivityFreqLabel" => "Tần suất hoạt động & tuyệt chiêu",
        "ActivityFreqRelaxed" => "Thư giãn (ngủ & nghỉ nhiều hơn)",
        "ActivityFreqBalanced" => "Cân bằng (đi lại, nghỉ & bung chiêu đều)",
        "ActivityFreqLively" => "Năng động (di chuyển & bung chiêu liên tục)",
        "GravityLabel" => "Bật trọng lực khi thả trong không trung",
        "DialoguesLabel" => "Hiển thị bong bóng thoại offline",
        "IdleActionsLabel" => "Cho phép động tác ngẫu nhiên (vẽ cọ / lộn vòng)",
        "WallClimbLabel" => "Cho phép leo lên cạnh trái/phải màn hình",
        "WindowPerchLabel" => "Cho phép đứng và đi trên mép cửa sổ ứng dụng",
        "BreakSectionTitle" => "Nhắc nhở nghỉ ngơi (Break Reminder)",
        "BreakEnableLabel" => "Bật nhắc nhở đứng dậy nghỉ ngơi / uống nước",
        "BreakIntervalLabel" => "Chu kỳ nhắc (phút)",
        "BreakResetSleepLabel" => "Tự đặt lại bộ đếm sau khi máy ngủ (> 3 phút)",
        "BreakNextIn" => "Lần nhắc tiếp theo còn:",
        "BtnTestBreak" => "Xem thử thông báo nhắc nghỉ",
        "BtnResetBreak" => "Đặt lại bộ đếm",
        "DisplayHeader" => "Hiển thị, Hiệu năng & Hệ thống",
        "DisplayDesc" => "Tinh chỉnh độ mượt, kích thước theo DPI và các tùy chọn tránh làm phiền.",
        "ScaleLabel" => "Kích thước nhân vật",
        "OpacityLabel" => "Độ đậm hiển thị",
        "MaxFpsLabel" => "Giới hạn FPS vật lý",
        "ClickThroughLabel" => "Chế độ xuyên chuột (bỏ qua mọi click vào nhân vật)",
        "FullscreenLabel" => "Tự ẩn chỉ khi chạy game/video toàn màn hình thật (F11)",
        "StartupLabel" => "Khởi động cùng Windows (không cần quyền Admin)",
        "LanguageLabel" => "Ngôn ngữ giao diện & lời thoại",
        "DiagHeader" => "Chẩn đoán hiệu năng & Thông tin",
        "DiagDesc" => "Theo dõi mức tiêu thụ tài nguyên thực tế và nhật ký hệ thống.",
        "DiagRam" => "RAM đang dùng (Working Set)",
        "DiagCpu" => "CPU ước tính",
        "DiagGdi" => "Win32 GDI Handles",
        "DiagState" => "Trạng thái FSM & Clip",
        "DiagDpi" => "Màn hình & DPI hiện tại",
        "DiagWarnings" => "Cảnh báo nạp gói nhân vật",
        "NoWarnings" => "Không có lỗi. Tất cả gói nhân vật đều hợp lệ.",
        "BtnOpenLogs" => "Mở thư mục Log",
        "BtnSummonNow" => "Đưa pet về giữa màn hình",
        "FooterNote" => "DeskMate v1.0.0 • MIT License • 100% Offline",
        _ => key
    };

    private static string GetEn(string key) => key switch
    {
        "AppTitle" => "DeskMate — Control Center",
        "AppSubtitle" => "Lightweight offline desktop companion for Windows",
        "NavCharacters" => "Characters",
        "NavBehavior" => "Behavior & Break",
        "NavDisplay" => "Display & System",
        "NavDiagnostics" => "Diagnostics",
        "TrayCharacter" => "Switch Character",
        "TrayModeFree" => "Mode: Free Roam",
        "TrayModePinned" => "Mode: Pinned",
        "TrayClickThrough" => "Click-Through",
        "TrayBreakEnabled" => "Break Reminder",
        "TrayTestBreak" => "Trigger Break Prompt Now",
        "TraySummon" => "Summon to Center",
        "TraySettings" => "Settings & Gallery...",
        "TrayExit" => "Exit DeskMate",
        "BubbleDone" => "Done",
        "BubbleSnooze" => "+5 min",
        "CharsHeader" => "Character Gallery",
        "CharsDesc" => "Switch your active companion or open the characters folder to add custom sprite packs.",
        "BtnApply" => "Active",
        "BtnSelect" => "Use Character",
        "BtnOpenCharsFolder" => "Open characters folder",
        "BtnReloadPacks" => "Reload packs",
        "StatesLabel" => "states",
        "BehaviorHeader" => "Behavior & Break Reminder",
        "BehaviorDesc" => "Configure roaming, gravity physics, and non-intrusive offline break prompts.",
        "ModeLabel" => "Position Mode",
        "ModeFreeDesc" => "Roam freely along the taskbar, sit, sleep, and perform actions",
        "ModePinnedDesc" => "Stay anchored where placed (still interactive on click/petting)",
        "WalkSpeedLabel" => "Walk speed",
        "ActivityFreqLabel" => "Activity & special animation frequency",
        "ActivityFreqRelaxed" => "Relaxed (naps & sits more often)",
        "ActivityFreqBalanced" => "Balanced (healthy mix of roaming & specials)",
        "ActivityFreqLively" => "Lively (frequent roaming, climbs & specials)",
        "GravityLabel" => "Enable gravity when released mid-air",
        "DialoguesLabel" => "Show offline speech bubbles",
        "IdleActionsLabel" => "Allow occasional idle tricks (ink brush / magic)",
        "WallClimbLabel" => "Allow climbing along left/right screen edges",
        "WindowPerchLabel" => "Allow landing and walking on app windows",
        "BreakSectionTitle" => "Break Reminder",
        "BreakEnableLabel" => "Enable periodic stretch & hydration reminders",
        "BreakIntervalLabel" => "Interval (minutes)",
        "BreakResetSleepLabel" => "Reset timer automatically after long sleep (> 3 min)",
        "BreakNextIn" => "Next reminder in:",
        "BtnTestBreak" => "Preview break reminder",
        "BtnResetBreak" => "Reset timer",
        "DisplayHeader" => "Display, Performance & System",
        "DisplayDesc" => "Tune visual scale, frame rate cap, fullscreen awareness, and startup preferences.",
        "ScaleLabel" => "Character scale",
        "OpacityLabel" => "Opacity",
        "MaxFpsLabel" => "Physics FPS cap",
        "ClickThroughLabel" => "Click-through mode (ignore all mouse clicks on pet)",
        "FullscreenLabel" => "Auto-hide only during true fullscreen (F11 / games)",
        "StartupLabel" => "Start automatically with Windows (per-user, no UAC)",
        "LanguageLabel" => "UI & dialogue language",
        "DiagHeader" => "Performance Diagnostics & About",
        "DiagDesc" => "Live process memory, GDI handle health, simulation state, and pack validation output.",
        "DiagRam" => "Memory (Working Set)",
        "DiagCpu" => "Estimated CPU",
        "DiagGdi" => "Win32 GDI Handles",
        "DiagState" => "FSM State & Clip",
        "DiagDpi" => "Active Monitor & DPI",
        "DiagWarnings" => "Character Pack Warnings",
        "NoWarnings" => "All discovered character packs passed validation cleanly.",
        "BtnOpenLogs" => "Open Logs Folder",
        "BtnSummonNow" => "Summon Pet to Center",
        "FooterNote" => "DeskMate v1.0.0 • MIT License • 100% Offline",
        _ => key
    };
}
