using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Models;

namespace QLStudy.Infrastructure.Data;

public static class MathStudyCardSeedPack
{
    private const string DefaultAuthor = "Tổ Toán QLStudy";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public sealed record CardSeedTemplate(
        string BaseSlug,
        string GradeLevel,
        string TopicName,
        string Title,
        string Summary,
        string CardHighlightFormula,
        StudyCardContentPayload Content);

    public static void SeedForAllCentersIfMissing(QLStudyDbContext context)
    {
        var centers = context.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Select(c => new { c.Id, c.Code })
            .ToList();

        var existingCenterIds = context.StudyCards
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Select(sc => sc.CenterId)
            .Distinct()
            .ToHashSet();

        var usedShareCodes = context.StudyCards
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Select(sc => sc.ShareCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var added = false;
        foreach (var center in centers)
        {
            if (existingCenterIds.Contains(center.Id))
            {
                continue;
            }

            AddTemplatesForCenter(context, center.Id, center.Code, usedShareCodes);
            added = true;
        }

        if (added)
        {
            context.SaveChanges();
        }
    }

    public static void QueueTemplatesForNewCenter(QLStudyDbContext context, int centerId, string centerCode)
    {
        var usedShareCodes = context.StudyCards
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Select(sc => sc.ShareCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        AddTemplatesForCenter(context, centerId, centerCode, usedShareCodes);
    }

    private static void AddTemplatesForCenter(
        QLStudyDbContext context,
        int centerId,
        string centerCode,
        HashSet<string> usedShareCodes)
    {
        var templates = BuildLowerGradeTemplates()
            .Concat(MathStudyCardUpperGradesPack.BuildUpperGradeTemplates())
            .ToList();

        var now = DateTime.UtcNow;
        foreach (var tpl in templates)
        {
            var preferredCode = centerId == 1
                ? tpl.BaseSlug
                : $"{centerCode}-{tpl.BaseSlug}";

            var uniqueCode = ReserveUniqueCode(preferredCode, centerId, usedShareCodes);
            context.StudyCards.Add(new StudyCard
            {
                CenterId = centerId,
                ShareCode = uniqueCode,
                SubjectName = "Toán",
                GradeLevel = tpl.GradeLevel,
                TopicName = tpl.TopicName,
                Title = tpl.Title,
                Summary = tpl.Summary,
                CardHighlightFormula = tpl.CardHighlightFormula,
                ContentJson = JsonSerializer.Serialize(tpl.Content, JsonOptions),
                IsPublished = true,
                CreatedByName = DefaultAuthor,
                CreatedAt = now,
                UpdatedAt = now
            });
        }
    }

    private static string ReserveUniqueCode(string preferred, int centerId, HashSet<string> usedShareCodes)
    {
        if (usedShareCodes.Add(preferred))
        {
            return preferred;
        }

        var fallback = $"c{centerId}-{preferred}";
        var idx = 2;
        while (!usedShareCodes.Add(fallback))
        {
            fallback = $"c{centerId}-{preferred}-{idx}";
            idx++;
        }

        return fallback;
    }

    private static IReadOnlyList<CardSeedTemplate> BuildLowerGradeTemplates() =>
    [
        BuildGrade6PowersCard(),
        BuildGrade6DivisibilityCard(),
        BuildGrade7RationalPowersCard(),
        BuildGrade7ProportionsCard()
    ];

    private static CardSeedTemplate BuildGrade6PowersCard() =>
        new(
            "toan6-luy-thua",
            "Lớp 6",
            "Số tự nhiên & Lũy thừa",
            "Lũy thừa với số mũ tự nhiên",
            "Trọn bộ công thức nhân, chia hai lũy thừa cùng cơ số, lũy thừa của lũy thừa và cách tìm số mũ x.",
            "a^m \\cdot a^n = a^{m+n}   |   a^m : a^n = a^{m-n}",
            new StudyCardContentPayload
            {
                Formulas =
                [
                    new()
                    {
                        Name = "1. Định nghĩa lũy thừa bậc n của a",
                        Expression = "a^n = a \\cdot a \\cdot \\dots \\cdot a \\quad (n \\text{ thừa số } a, n \\neq 0)",
                        Note = "Trong đó a là cơ số, n là số mũ. Quy ước đặc biệt: $a^1 = a$ và $a^0 = 1$ (với $a \\neq 0$)."
                    },
                    new()
                    {
                        Name = "2. Nhân hai lũy thừa cùng cơ số",
                        Expression = "a^m \\cdot a^n = a^{m+n}",
                        Note = "Giữ nguyên cơ số a, cộng hai số mũ m và n lại với nhau."
                    },
                    new()
                    {
                        Name = "3. Chia hai lũy thừa cùng cơ số",
                        Expression = "a^m : a^n = a^{m-n} \\quad (a \\neq 0, m \\ge n)",
                        Note = "Giữ nguyên cơ số a, lấy số mũ bị chia trừ đi số mũ chia."
                    },
                    new()
                    {
                        Name = "4. Lũy thừa của một lũy thừa",
                        Expression = "(a^m)^n = a^{m \\cdot n}",
                        Note = "Giữ nguyên cơ số a, nhân hai số mũ m và n."
                    },
                    new()
                    {
                        Name = "5. Lũy thừa của một tích",
                        Expression = "(a \\cdot b)^n = a^n \\cdot b^n",
                        Note = "Dùng để nhóm nhanh các cặp số tròn chục như $2^n \\cdot 5^n = 10^n$."
                    }
                ],
                Examples =
                [
                    new()
                    {
                        Problem = "Ví dụ 1: Viết gọn kết quả dưới dạng một lũy thừa: "
                            + "a) $3^4 \\cdot 3^5$;  b) $5^8 : 5^2$;  c) $(2^3)^4$.",
                        Solution = "a) $3^4 \\cdot 3^5 = 3^{4+5} = 3^9$.\n"
                            + "b) $5^8 : 5^2 = 5^{8-2} = 5^6$.\n"
                            + "c) $(2^3)^4 = 2^{3 \\cdot 4} = 2^{12}$."
                    },
                    new()
                    {
                        Problem = "Ví dụ 2: Tính giá trị biểu thức $A = 2^4 \\cdot 5 - (13^2 - 12^2) : 5^0$.",
                        Solution = "Bước 1: Tính từng lũy thừa: $2^4 = 16$; $13^2 = 169$; $12^2 = 144$; $5^0 = 1$.\n"
                            + "Bước 2: Thay vào biểu thức: $A = 16 \\cdot 5 - (169 - 144) : 1 = 80 - 25 = 55$."
                    },
                    new()
                    {
                        Problem = "Ví dụ 3 (Tìm x ở số mũ): Tìm số tự nhiên $x$ biết $2^{x+1} = 32$.",
                        Solution = "Bước 1: Đưa $32$ về lũy thừa cơ số $2$: ta có $32 = 2^5$.\n"
                            + "Bước 2: Khi đó $2^{x+1} = 2^5 \\Rightarrow x + 1 = 5 \\Rightarrow x = 4$."
                    }
                ],
                Quizzes =
                [
                    new()
                    {
                        Question = "Kết quả phép tính $7^6 : 7^2 \\cdot 7^3$ viết dưới dạng một lũy thừa là:",
                        Options = ["$7^1$", "$7^7$", "$7^9$", "$7^{11}$"],
                        CorrectIndex = 1,
                        Explanation = "Thực hiện từ trái sang phải: $7^6 : 7^2 = 7^{6-2} = 7^4$, sau đó $7^4 \\cdot 7^3 = 7^{4+3} = 7^7$."
                    },
                    new()
                    {
                        Question = "Giá trị của biểu thức $2026^0 + 3^3$ bằng bao nhiêu?",
                        Options = ["$9$", "$10$", "$27$", "$28$"],
                        CorrectIndex = 3,
                        Explanation = "Mọi số khác 0 mũ 0 đều bằng 1 nên $2026^0 = 1$, còn $3^3 = 27$. Vậy $1 + 27 = 28$."
                    },
                    new()
                    {
                        Question = "Số tự nhiên $x$ thỏa mãn $3^{2x - 1} = 27$ là:",
                        Options = ["$x = 1$", "$x = 2$", "$x = 3$", "$x = 5$"],
                        CorrectIndex = 1,
                        Explanation = "Ta có $27 = 3^3 \\Rightarrow 2x - 1 = 3 \\Rightarrow 2x = 4 \\Rightarrow x = 2$."
                    }
                ],
                Exercises =
                [
                    new()
                    {
                        Level = "Cơ bản",
                        Problem = "Bài 1: Tính hợp lý biểu thức $B = 2^3 \\cdot 5^3 - 3 \\cdot (4^2 + 2^3)$.",
                        Hint = "Áp dụng $2^3 \\cdot 5^3 = (2 \\cdot 5)^3 = 10^3$ để nhẩm nhanh vế đầu.",
                        Solution = "Ta có $2^3 \\cdot 5^3 = (2 \\cdot 5)^3 = 10^3 = 1000$.\n"
                            + "Trong ngoặc: $4^2 + 2^3 = 16 + 8 = 24$.\n"
                            + "Vậy $B = 1000 - 3 \\cdot 24 = 1000 - 72 = 928$."
                    },
                    new()
                    {
                        Level = "Vận dụng",
                        Problem = "Bài 2: Tìm số tự nhiên $x$ biết $5^x + 5^{x+2} = 650$.",
                        Hint = "Tách $5^{x+2} = 5^x \\cdot 5^2$, sau đó đặt nhân tử chung $5^x$ ra ngoài.",
                        Solution = "$5^x + 5^x \\cdot 5^2 = 650 \\Rightarrow 5^x \\cdot (1 + 25) = 650$\n"
                            + "$\\Rightarrow 5^x \\cdot 26 = 650 \\Rightarrow 5^x = 650 : 26 = 25 = 5^2 \\Rightarrow x = 2$."
                    }
                ]
            });

    private static CardSeedTemplate BuildGrade6DivisibilityCard() =>
        new(
            "toan6-chia-het-ucln",
            "Lớp 6",
            "Tính chia hết & Số nguyên tố",
            "Dấu hiệu chia hết & ƯCLN – BCNN",
            "Quy tắc nhận biết nhanh chia hết cho 2, 3, 5, 9 và 3 bước tìm ƯCLN, BCNN bằng thừa số nguyên tố.",
            "(a, b) = \\text{ƯCLN} \\cdot \\text{BCNN} = a \\cdot b",
            new StudyCardContentPayload
            {
                Formulas =
                [
                    new()
                    {
                        Name = "1. Dấu hiệu chia hết cho 2 và 5 (Xem chữ số tận cùng)",
                        Expression = "\\text{Tận cùng } \\{0; 2; 4; 6; 8\\} \\vdots 2   |   \\text{Tận cùng } \\{0; 5\\} \\vdots 5",
                        Note = "Số vừa chia hết cho 2 vừa chia hết cho 5 thì có chữ số tận cùng là 0."
                    },
                    new()
                    {
                        Name = "2. Dấu hiệu chia hết cho 3 và 9 (Xem tổng các chữ số)",
                        Expression = "(\\text{Tổng các chữ số}) \\vdots 9 \\Rightarrow N \\vdots 9 \\text{ và } N \\vdots 3",
                        Note = "Chú ý: Số chia hết cho 9 thì luôn chia hết cho 3, nhưng chia hết cho 3 chưa chắc chia hết cho 9."
                    },
                    new()
                    {
                        Name = "3. Quy tắc tìm ƯCLN và BCNN",
                        Expression = "\\text{ƯCLN}: \\text{Thừa số CHUNG, mũ NHỎ nhất}   |   "
                            + "\\text{BCNN}: \\text{CHUNG & RIÊNG, mũ LỚN nhất}",
                        Note = "Mối liên hệ đặc biệt với hai số dương a, b: "
                            + "$\\text{ƯCLN}(a, b) \\cdot \\text{BCNN}(a, b) = a \\cdot b$."
                    }
                ],
                Examples =
                [
                    new()
                    {
                        Problem = "Ví dụ: Tìm $\\text{ƯCLN}(36, 60)$ và $\\text{BCNN}(36, 60)$.",
                        Solution = "Bước 1: Phân tích ra thừa số nguyên tố: $36 = 2^2 \\cdot 3^2$; $60 = 2^2 \\cdot 3 \\cdot 5$.\n"
                            + "Bước 2: $\\text{ƯCLN}(36, 60) = 2^2 \\cdot 3 = 12$ (chọn chung, mũ nhỏ).\n"
                            + "Bước 3: $\\text{BCNN}(36, 60) = 2^2 \\cdot 3^2 \\cdot 5 = 180$ (chọn chung & riêng, mũ lớn)."
                    }
                ],
                Quizzes =
                [
                    new()
                    {
                        Question = "Tìm chữ số $x$ để số $\\overline{4x5}$ chia hết cho cả $5$ và $9$:",
                        Options = ["$x = 0$", "$x = 3$", "$x = 5$", "$x = 7$"],
                        CorrectIndex = 0,
                        Explanation = "Số tận cùng là 5 nên luôn chia hết cho 5. Để chia hết cho 9 thì "
                            + "$4 + x + 5 = 9 + x \\vdots 9$, trong các đáp án có $x = 0$ thỏa mãn (số 405)."
                    },
                    new()
                    {
                        Question = "Ước chung lớn nhất $\\text{ƯCLN}(18, 24)$ bằng bao nhiêu?",
                        Options = ["$3$", "$6$", "$12$", "$72$"],
                        CorrectIndex = 1,
                        Explanation = "Ta có $18 = 2 \\cdot 3^2$ và $24 = 2^3 \\cdot 3$. "
                            + "Chọn thừa số nguyên tố chung với số mũ nhỏ nhất: $\\text{ƯCLN}(18, 24) = 2 \\cdot 3 = 6$."
                    }
                ],
                Exercises =
                [
                    new()
                    {
                        Level = "Thực tế",
                        Problem = "Một đội y tế có 24 bác sĩ và 108 điều dưỡng. Có thể chia đội y tế đó nhiều nhất "
                            + "thành mấy tổ để số bác sĩ và điều dưỡng được chia đều vào các tổ?",
                        Hint = "Số tổ nhiều nhất chính là $\\text{ƯCLN}(24, 108)$.",
                        Solution = "Phân tích: $24 = 2^3 \\cdot 3$; $108 = 2^2 \\cdot 3^3$.\n"
                            + "Số tổ nhiều nhất là $\\text{ƯCLN}(24, 108) = 2^2 \\cdot 3 = 12$ tổ "
                            + "(mỗi tổ có 2 bác sĩ và 9 điều dưỡng)."
                    }
                ]
            });

    private static CardSeedTemplate BuildGrade7RationalPowersCard() =>
        new(
            "toan7-luy-thua-huu-ti",
            "Lớp 7",
            "Số hữu tỉ",
            "Số hữu tỉ & Lũy thừa của một số hữu tỉ",
            "Quy tắc lũy thừa của phân số, dấu của lũy thừa cơ số âm và thứ tự thực hiện phép tính số hữu tỉ.",
            "(\\frac{a}{b})^n = \\frac{a^n}{b^n}   |   (\\frac{a}{b})^m \\cdot (\\frac{a}{b})^n = (\\frac{a}{b})^{m+n}",
            new StudyCardContentPayload
            {
                Formulas =
                [
                    new()
                    {
                        Name = "1. Lũy thừa của một thương (Phân số)",
                        Expression = "(\\frac{a}{b})^n = \\frac{a^n}{b^n} \\quad (b \\neq 0)",
                        Note = "Áp dụng chiều ngược lại $\\frac{a^n}{b^n} = (\\frac{a}{b})^n$ "
                            + "giúp rút gọn phân số lũy thừa rất nhanh."
                    },
                    new()
                    {
                        Name = "2. Quy tắc dấu khi cơ số âm",
                        Expression = "(-a)^{2k} = a^{2k} > 0   |   (-a)^{2k+1} = -a^{2k+1}",
                        Note = "Số âm mũ CHẴN ra kết quả DƯƠNG; số âm mũ LẺ ra kết quả ÂM."
                    }
                ],
                Examples =
                [
                    new()
                    {
                        Problem = "Ví dụ: Tính nhanh $M = (\\frac{-2}{3})^3 \\cdot (\\frac{-3}{2})^2$.",
                        Solution = "Ta có $(\\frac{-2}{3})^3 = \\frac{-8}{27}$ và $(\\frac{-3}{2})^2 = \\frac{9}{4}$.\n"
                            + "Suy ra $M = \\frac{-8}{27} \\cdot \\frac{9}{4} = \\frac{-2}{3}$."
                    }
                ],
                Quizzes =
                [
                    new()
                    {
                        Question = "Giá trị của biểu thức $(\\frac{-1}{2})^4$ bằng:",
                        Options = ["$\\frac{-1}{16}$", "$\\frac{1}{16}$", "$\\frac{-1}{8}$", "$\\frac{1}{8}$"],
                        CorrectIndex = 1,
                        Explanation = "Số mũ 4 là số chẵn nên kết quả mang dấu dương: "
                            + "$(\\frac{-1}{2})^4 = \\frac{1^4}{2^4} = \\frac{1}{16}$."
                    },
                    new()
                    {
                        Question = "Kết quả rút gọn của $\\frac{15^4}{5^4}$ là:",
                        Options = ["$3$", "$3^4 = 81$", "$10^4$", "$3^0 = 1$"],
                        CorrectIndex = 1,
                        Explanation = "$\\frac{15^4}{5^4} = (\\frac{15}{5})^4 = 3^4 = 81$."
                    }
                ],
                Exercises =
                [
                    new()
                    {
                        Level = "Vận dụng",
                        Problem = "Tìm $x$ biết $(x - \\frac{1}{2})^2 = \\frac{9}{16}$.",
                        Hint = "Chú ý bình phương bằng $\\frac{9}{16} = (\\frac{3}{4})^2$ "
                            + "luôn có 2 trường hợp dấu dương và dấu âm!",
                        Solution = "Vì $\\frac{9}{16} = (\\frac{3}{4})^2 = (\\frac{-3}{4})^2$ nên:\n"
                            + "TH1: $x - \\frac{1}{2} = \\frac{3}{4} \\Rightarrow x = \\frac{5}{4}$.\n"
                            + "TH2: $x - \\frac{1}{2} = \\frac{-3}{4} \\Rightarrow x = \\frac{-1}{4}$."
                    }
                ]
            });

    private static CardSeedTemplate BuildGrade7ProportionsCard() =>
        new(
            "toan7-ti-le-thuc",
            "Lớp 7",
            "Tỉ lệ thức & Đại lượng tỉ lệ",
            "Tỉ lệ thức & Tính chất dãy tỉ số bằng nhau",
            "Công thức nhân chéo tỉ lệ thức và phương pháp giải toán tìm x, y, z theo dãy tỉ số bằng nhau.",
            "\\frac{a}{b} = \\frac{c}{d} = \\frac{a + c}{b + d} = \\frac{a - c}{b - d}",
            new StudyCardContentPayload
            {
                Formulas =
                [
                    new()
                    {
                        Name = "1. Tính chất cơ bản của tỉ lệ thức",
                        Expression = "\\frac{a}{b} = \\frac{c}{d} \\Leftrightarrow a \\cdot d = b \\cdot c \\quad (b, d \\neq 0)",
                        Note = "Tích ngoại tỉ bằng tích trung tỉ."
                    },
                    new()
                    {
                        Name = "2. Tính chất dãy tỉ số bằng nhau",
                        Expression = "\\frac{x}{a} = \\frac{y}{b} = \\frac{z}{c} = \\frac{x + y + z}{a + b + c}",
                        Note = "Nếu bài cho $2x + 3y$, ta nhân cả tử và mẫu tỉ số thứ nhất với 2, "
                            + "tỉ số thứ hai với 3 rồi cộng lại."
                    }
                ],
                Examples =
                [
                    new()
                    {
                        Problem = "Ví dụ: Tìm hai số $x, y$ biết $\\frac{x}{3} = \\frac{y}{5}$ và $x + y = 32$.",
                        Solution = "Áp dụng tính chất dãy tỉ số bằng nhau:\n"
                            + "$\\frac{x}{3} = \\frac{y}{5} = \\frac{x + y}{3 + 5} = \\frac{32}{8} = 4$.\n"
                            + "Suy ra $x = 4 \\cdot 3 = 12$ và $y = 4 \\cdot 5 = 20$."
                    }
                ],
                Quizzes =
                [
                    new()
                    {
                        Question = "Nếu $\\frac{x}{4} = \\frac{y}{7}$ và $y - x = 15$ thì giá trị của $x$ là:",
                        Options = ["$x = 5$", "$x = 12$", "$x = 20$", "$x = 35$"],
                        CorrectIndex = 2,
                        Explanation = "$\\frac{x}{4} = \\frac{y}{7} = \\frac{y - x}{7 - 4} = \\frac{15}{3} = 5 \\Rightarrow x = 5 \\cdot 4 = 20$."
                    }
                ],
                Exercises =
                [
                    new()
                    {
                        Level = "Thực tế",
                        Problem = "Số cây trồng được của ba lớp 7A, 7B, 7C tỉ lệ với 4; 5; 6. Biết tổng số cây "
                            + "ba lớp trồng được là 90 cây. Tính số cây mỗi lớp.",
                        Hint = "Gọi số cây ba lớp là $a, b, c$ ($a, b, c \\in \\mathbb{N}^*$). "
                            + "Lập dãy $\\frac{a}{4} = \\frac{b}{5} = \\frac{c}{6}$.",
                        Solution = "Ta có $\\frac{a}{4} = \\frac{b}{5} = \\frac{c}{6} = \\frac{a + b + c}{4 + 5 + 6} = \\frac{90}{15} = 6$.\n"
                            + "Vậy lớp 7A trồng $24$ cây, lớp 7B trồng $30$ cây, lớp 7C trồng $36$ cây."
                    }
                ]
            });
}
