using DeskMate.Core.Models;
using DeskMate.Core.Services;

namespace DeskMate.Core.Engine;

/// <summary>
/// Selects offline contextual dialogue lines in Vietnamese or English while avoiding immediate repeats.
/// </summary>
public sealed class DialogueEngine
{
    private readonly IClock _clock;
    private readonly IRandomSource _random;
    private readonly Dictionary<DialogueCategory, string> _lastLineByCategory = [];

    /// <summary>Initializes a new instance of <see cref="DialogueEngine"/>.</summary>
    public DialogueEngine(IClock clock, IRandomSource random)
    {
        _clock = clock;
        _random = random;
    }

    /// <summary>Gets a context-appropriate line for the active character and language.</summary>
    public string PickLine(CharacterManifest manifest, AppLanguage language, DialogueCategory category, int breakMinutes = 45)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        string langCode = language == AppLanguage.En ? "en" : "vi";
        IReadOnlyList<string> pool = ResolveCharacterPool(manifest, langCode, category);
        if (pool.Count == 0)
        {
            pool = GetDefaultPool(language, category, _clock.LocalNow.Hour, breakMinutes);
        }

        if (pool.Count == 1)
        {
            string only = FormatLine(pool[0], breakMinutes);
            _lastLineByCategory[category] = only;
            return only;
        }

        _lastLineByCategory.TryGetValue(category, out string? previous);
        int chosenIndex = _random.NextInt(0, pool.Count);
        string candidate = FormatLine(pool[chosenIndex], breakMinutes);

        if (string.Equals(candidate, previous, StringComparison.Ordinal))
        {
            chosenIndex = (chosenIndex + 1) % pool.Count;
            candidate = FormatLine(pool[chosenIndex], breakMinutes);
        }

        _lastLineByCategory[category] = candidate;
        return candidate;
    }

    /// <summary>
    /// Creates a pre-populated starter dialogue set containing DeskMate's trendy default quotes for character creation.
    /// </summary>
    public static CharacterDialogueSet CreateStarterDialogueSet(AppLanguage language) => new()
    {
        Greet = GetDefaultPool(language, DialogueCategory.Greet, 14, 45).ToList(),
        Click = GetDefaultPool(language, DialogueCategory.Click, 14, 45).ToList(),
        Pet = GetDefaultPool(language, DialogueCategory.Pet, 14, 45).ToList(),
        Drag = GetDefaultPool(language, DialogueCategory.Drag, 14, 45).ToList(),
        Idle = GetDefaultPool(language, DialogueCategory.Idle, 14, 45).ToList(),
        BreakReminder =
        [
            language == AppLanguage.En
                ? "Focus streak: {minutes} min! Stand up, stretch, and hydrate before overheating!"
                : "Tập trung {minutes} phút rồi bạn ơi! Đứng dậy vươn vai làm ngụm nước kẻo sập nguồn nha!"
        ]
    };

    private static string FormatLine(string template, int breakMinutes) =>
        template.Replace("{minutes}", breakMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private static IReadOnlyList<string> ResolveCharacterPool(CharacterManifest manifest, string langCode, DialogueCategory category)
    {
        if (!manifest.Dialogues.TryGetValue(langCode, out CharacterDialogueSet? set))
        {
            return [];
        }

        IReadOnlyList<string> rawPool = category switch
        {
            DialogueCategory.Greet => set.Greet,
            DialogueCategory.Click => set.Click,
            DialogueCategory.Pet => set.Pet,
            DialogueCategory.Drag => set.Drag,
            DialogueCategory.Idle => set.Idle,
            DialogueCategory.BreakReminder => set.BreakReminder,
            _ => []
        };

        if (rawPool.Count == 0)
        {
            return [];
        }

        // Fast zero-allocation path when every line is non-blank.
        for (int i = 0; i < rawPool.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(rawPool[i]))
            {
                return rawPool.Where(static line => !string.IsNullOrWhiteSpace(line)).ToList();
            }
        }

        return rawPool;
    }

    private static IReadOnlyList<string> GetDefaultPool(AppLanguage language, DialogueCategory category, int hour, int breakMinutes)
    {
        if (language == AppLanguage.En)
        {
            return category switch
            {
                DialogueCategory.Greet => hour switch
                {
                    >= 5 and < 12 => ["Morning! Coffee first, conquer the world second.", "New day, zero lag. Let's cook!"],
                    >= 12 and < 18 => ["Afternoon check-in! Still lock-in mode?", "Vibe check: staying hydrated and main-character ready?"],
                    _ => ["Night owl shift activated~ Don't fry your eyes!", "Late-night grind? Respect, just don't skip sleep!"]
                },
                DialogueCategory.Click =>
                [
                    "Yep, main character on duty!",
                    "Ping 1ms — called and delivered!",
                    "Careful, poking too much unlocks my secret trick~",
                    "Double-click me for a real plot twist!"
                ],
                DialogueCategory.Pet =>
                [
                    "Mood +999! Lowkey needed that~",
                    "Other pets could never match this vibe.",
                    "Battery recharged to 100%, let's roll!",
                    "Peak head-pat accuracy, 10/10!"
                ],
                DialogueCategory.Drag =>
                [
                    "Whoa—unscheduled airtime!",
                    "Careful, I'm too cool to drop casually~",
                    "Fast-travel unlocked!",
                    "Easy on the grip, VIP cargo here!"
                ],
                DialogueCategory.Idle =>
                [
                    "Zero thoughts, just vibing on your taskbar.",
                    "Other apps shy away when I'm on screen~",
                    "Deadline chasing you? Call it cardio and stretch!",
                    "Just standing here looking effortlessly cool."
                ],
                DialogueCategory.BreakReminder => [$"Focus streak: {breakMinutes} min! Stand up, stretch, and hydrate before overheating!"],
                _ => ["Hey!"]
            };
        }

        return category switch
        {
            DialogueCategory.Greet => hour switch
            {
                >= 5 and < 12 => ["Chào buổi sáng! Cà phê chưa hay chạy bằng đam mê?", "Lên đồ rồi, nay cùng nhau gánh team mượt mà nha!"],
                >= 12 and < 18 => ["Chiều rồi đó! Pin bạn còn bao nhiêu phần trăm?", "Có mình canh màn hình, bạn cứ yên tâm mà flex trình!"],
                _ => ["Ca đêm lên sóng~ Nhớ giữ mắt kẻo mai thành gấu trúc nha!", "Khuya rồi mà vẫn cày hả? Nể thực sự, nhớ uống ngụm nước đó!"]
            },
            DialogueCategory.Click =>
            [
                "Alo, có mặt liền — gọi gì thế?",
                "Ấn nhẹ thôi, xịn quá chạm vào là dính vibe đó nha!",
                "Thử double-click đi, cho xem chiêu đỉnh nè!",
                "Đừng nhìn chằm chằm nữa, ngại á... à mà cứ nhìn đi!"
            ],
            DialogueCategory.Pet =>
            [
                "Ủa tự nhiên thấy yêu đời ngang luôn á~",
                "Đỉnh nóc kịch trần! Nạp đầy 100% mana rồi!",
                "Xoa thế này dễ nghiện lắm nha~",
                "Thằng khác ngại lại gần, tại.. ngán vibe của tụi mình đó!"
            ],
            DialogueCategory.Drag =>
            [
                "Á á, mở chế độ bay không cần cánh!",
                "Nhẹ tay thôi sếp ơi, hàng hiếm dễ dỗi đó~",
                "Định thả mình đi đâu thế? Hạ cánh ngầu liền nè!",
                "Tốc biến xuyên màn hình luôn!"
            ],
            DialogueCategory.Idle =>
            [
                "Thằng khác ngại tán em, tại.. ngán anh.",
                "Không làm gì cả nhưng vẫn thấy bản thân rất chill.",
                "Deadline dí thì chạy, chứ thần thái vẫn phải sang!",
                "Tín hiệu vũ trụ nhắc bạn thả lỏng vai một xíu đó~"
            ],
            DialogueCategory.BreakReminder => [$"Tập trung {breakMinutes} phút rồi bạn ơi! Đứng dậy vươn vai làm ngụm nước kẻo sập nguồn nha!"],
            _ => ["Hello bạn hiền!"]
        };
    }
}
