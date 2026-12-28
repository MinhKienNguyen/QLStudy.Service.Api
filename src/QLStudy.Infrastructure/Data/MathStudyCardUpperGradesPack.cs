using QLStudy.Domain.Models;

namespace QLStudy.Infrastructure.Data;

internal static class MathStudyCardUpperGradesPack
{
    public static IReadOnlyList<MathStudyCardSeedPack.CardSeedTemplate> BuildUpperGradeTemplates() =>
    [
        BuildGrade8IdentitiesCard(),
        BuildGrade8PythagoreCard(),
        BuildGrade9SquareRootCard(),
        BuildGrade9VieteCard()
    ];

    private static MathStudyCardSeedPack.CardSeedTemplate BuildGrade8IdentitiesCard() =>
        new(
            "toan8-hang-dang-thuc",
            "Lớp 8",
            "Đa thức & Phân tích nhân tử",
            "7 Hằng đẳng thức đáng nhớ",
            "Bảng tra nhanh 7 hằng đẳng thức bậc 2, bậc 3 dùng để khai triển rút gọn "
                + "và phân tích đa thức thành nhân tử.",
            "(A \\pm B)^2 = A^2 \\pm 2AB + B^2   |   A^2 - B^2 = (A - B)(A + B)",
            new StudyCardContentPayload
            {
                Formulas =
                [
                    new()
                    {
                        Name = "1 & 2. Bình phương của một tổng / một hiệu",
                        Expression = "(A + B)^2 = A^2 + 2AB + B^2   |   (A - B)^2 = A^2 - 2AB + B^2",
                        Note = "Luôn nhớ hạng tử ở giữa là $2AB$ (rất nhiều học sinh quên nhân 2)."
                    },
                    new()
                    {
                        Name = "3. Hiệu hai bình phương",
                        Expression = "A^2 - B^2 = (A - B)(A + B)",
                        Note = "Ứng dụng tính nhẩm nhanh: $53^2 - 47^2 = (53 - 47)(53 + 47) = 6 \\cdot 100 = 600$."
                    },
                    new()
                    {
                        Name = "4 & 5. Lập phương của một tổng / một hiệu",
                        Expression = "(A \\pm B)^3 = A^3 \\pm 3A^2B + 3AB^2 \\pm B^3",
                        Note = "Hệ số đối xứng theo tam giác Pascal: 1 – 3 – 3 – 1."
                    },
                    new()
                    {
                        Name = "6 & 7. Tổng và Hiệu hai lập phương",
                        Expression = "A^3 + B^3 = (A + B)(A^2 - AB + B^2)   |   A^3 - B^3 = (A - B)(A^2 + AB + B^2)",
                        Note = "Trong ngoặc bình phương thiếu chỉ là $\\mp AB$ (không có số 2!)."
                    }
                ],
                Examples =
                [
                    new()
                    {
                        Problem = "Ví dụ: Phân tích đa thức thành nhân tử: $P = x^2 - 6x + 9 - y^2$.",
                        Solution = "Nhóm 3 hạng tử đầu thành hằng đẳng thức: $P = (x^2 - 6x + 3^2) - y^2 = (x - 3)^2 - y^2$.\n"
                            + "Áp dụng hiệu hai bình phương: $P = (x - 3 - y)(x - 3 + y)$."
                    }
                ],
                Quizzes =
                [
                    new()
                    {
                        Question = "Khai triển biểu thức $(2x - 3)^2$ ta được:",
                        Options = ["$2x^2 - 6x + 9$", "$4x^2 - 6x + 9$", "$4x^2 - 12x + 9$", "$4x^2 + 12x + 9$"],
                        CorrectIndex = 2,
                        Explanation = "$(2x - 3)^2 = (2x)^2 - 2 \\cdot 2x \\cdot 3 + 3^2 = 4x^2 - 12x + 9$."
                    },
                    new()
                    {
                        Question = "Giá trị nhỏ nhất của biểu thức $A = x^2 - 4x + 9$ là:",
                        Options = ["$5$", "$4$", "$9$", "$2$"],
                        CorrectIndex = 0,
                        Explanation = "$A = (x^2 - 4x + 4) + 5 = (x - 2)^2 + 5 \\ge 5$ với mọi $x$. Dấu '=' xảy ra khi $x = 2$."
                    }
                ],
                Exercises =
                [
                    new()
                    {
                        Level = "Vận dụng",
                        Problem = "Cho $a + b = 7$ và $ab = 10$. Không tìm $a, b$, hãy tính giá trị của "
                            + "$S = a^2 + b^2$ và $T = a^3 + b^3$.",
                        Hint = "Biến đổi $a^2 + b^2 = (a + b)^2 - 2ab$ và $a^3 + b^3 = (a + b)^3 - 3ab(a + b)$.",
                        Solution = "$S = (a + b)^2 - 2ab = 7^2 - 2 \\cdot 10 = 49 - 20 = 29$.\n"
                            + "$T = (a + b)^3 - 3ab(a + b) = 7^3 - 3 \\cdot 10 \\cdot 7 = 343 - 210 = 133$."
                    }
                ]
            });

    private static MathStudyCardSeedPack.CardSeedTemplate BuildGrade8PythagoreCard() =>
        new(
            "toan8-dinh-ly-pythagore",
            "Lớp 8",
            "Hình học phẳng",
            "Định lý Pythagore trong tam giác vuông",
            "Công thức tính cạnh huyền, cạnh góc vuông và cách nhận biết tam giác vuông bằng bộ ba Pythagore.",
            "BC^2 = AB^2 + AC^2   (\\Delta ABC \\text{ vuông tại } A)",
            new StudyCardContentPayload
            {
                Formulas =
                [
                    new()
                    {
                        Name = "1. Định lý Pythagore thuận",
                        Expression = "\\Delta ABC \\text{ vuông tại } A \\Rightarrow BC^2 = AB^2 + AC^2",
                        Note = "Bình phương cạnh huyền bằng tổng bình phương hai cạnh góc vuông."
                    },
                    new()
                    {
                        Name = "2. Định lý Pythagore đảo & Bộ ba số vàng",
                        Expression = "(3; 4; 5)   |   (5; 12; 13)   |   (6; 8; 10)   |   (8; 15; 17)",
                        Note = "Nếu bình phương cạnh lớn nhất bằng tổng bình phương hai cạnh còn lại "
                            + "thì tam giác đó vuông."
                    }
                ],
                Examples =
                [
                    new()
                    {
                        Problem = "Ví dụ: Cho $\\Delta ABC$ vuông tại $A$ có $AB = 6\\text{ cm}$, "
                            + "$BC = 10\\text{ cm}$. Tính độ dài cạnh $AC$.",
                        Solution = "Áp dụng định lý Pythagore cho $\\Delta ABC$ vuông tại $A$:\n"
                            + "$BC^2 = AB^2 + AC^2 \\Rightarrow AC^2 = 10^2 - 6^2 = 100 - 36 = 64 \\Rightarrow AC = 8\\text{ cm}$."
                    }
                ],
                Quizzes =
                [
                    new()
                    {
                        Question = "Bộ ba độ dài nào sau đây là ba cạnh của một tam giác vuông?",
                        Options =
                        [
                            "$4\\text{ cm}, 5\\text{ cm}, 6\\text{ cm}$",
                            "$5\\text{ cm}, 12\\text{ cm}, 13\\text{ cm}$",
                            "$2\\text{ cm}, 3\\text{ cm}, 4\\text{ cm}$",
                            "$6\\text{ cm}, 7\\text{ cm}, 9\\text{ cm}$"
                        ],
                        CorrectIndex = 1,
                        Explanation = "Vì $5^2 + 12^2 = 25 + 144 = 169 = 13^2$ nên theo định lý Pythagore đảo "
                            + "đây là tam giác vuông."
                    }
                ],
                Exercises =
                [
                    new()
                    {
                        Level = "Thực tế",
                        Problem = "Một chiếc thang dài $5\\text{ m}$ dựa vào tường thẳng đứng, chân thang cách "
                            + "chân tường $3\\text{ m}$. Hỏi đầu trên của thang chạm tường ở độ cao bao nhiêu mét?",
                        Hint = "Tường, mặt đất và chiếc thang tạo thành tam giác vuông có cạnh huyền $5\\text{ m}$.",
                        Solution = "Gọi độ cao cần tìm là $h$ ($h > 0$). Theo định lý Pythagore:\n"
                            + "$h^2 + 3^2 = 5^2 \\Rightarrow h^2 = 25 - 9 = 16 \\Rightarrow h = 4\\text{ m}$."
                    }
                ]
            });

    private static MathStudyCardSeedPack.CardSeedTemplate BuildGrade9SquareRootCard() =>
        new(
            "toan9-can-bac-hai",
            "Lớp 9",
            "Căn thức bậc hai",
            "Căn bậc hai & Biến đổi biểu thức chứa căn",
            "Điều kiện xác định của căn thức, hằng đẳng thức căn A bình phương và trục căn thức ở mẫu.",
            "\\sqrt{A^2} = |A|   |   \\sqrt{A \\cdot B} = \\sqrt{A} \\cdot \\sqrt{B} \\; (A, B \\ge 0)",
            new StudyCardContentPayload
            {
                Formulas =
                [
                    new()
                    {
                        Name = "1. Điều kiện xác định & Hằng đẳng thức căn thức",
                        Expression = "\\sqrt{A} \\text{ xác định } \\Leftrightarrow A \\ge 0   |   \\sqrt{A^2} = |A|",
                        Note = "Nhớ xét dấu của $A$ trước khi phá trị tuyệt đối: $|A| = A$ nếu $A \\ge 0$, "
                            + "và $|A| = -A$ nếu $A < 0$."
                    },
                    new()
                    {
                        Name = "2. Đưa thừa số ra ngoài dấu căn & Trục căn bằng liên hợp",
                        Expression = "\\frac{C}{\\sqrt{A} - \\sqrt{B}} = \\frac{C(\\sqrt{A} + \\sqrt{B})}{A - B}",
                        Note = "Nhân cả tử và mẫu với biểu thức liên hợp để khử căn ở mẫu."
                    }
                ],
                Examples =
                [
                    new()
                    {
                        Problem = "Ví dụ: Rút gọn biểu thức $P = \\sqrt{(2 - \\sqrt{5})^2} + \\sqrt{20}$.",
                        Solution = "Vì $2 = \\sqrt{4} < \\sqrt{5}$ nên $2 - \\sqrt{5} < 0 \\Rightarrow |2 - \\sqrt{5}| = \\sqrt{5} - 2$.\n"
                            + "Mặt khác $\\sqrt{20} = \\sqrt{4 \\cdot 5} = 2\\sqrt{5}$.\n"
                            + "Vậy $P = (\\sqrt{5} - 2) + 2\\sqrt{5} = 3\\sqrt{5} - 2$."
                    }
                ],
                Quizzes =
                [
                    new()
                    {
                        Question = "Điều kiện xác định của biểu thức $\\sqrt{2x - 6}$ là:",
                        Options = ["$x > 3$", "$x \\ge 3$", "$x \\le 3$", "$x \\ge -3$"],
                        CorrectIndex = 1,
                        Explanation = "Biểu thức trong căn không âm: $2x - 6 \\ge 0 \\Leftrightarrow 2x \\ge 6 \\Leftrightarrow x \\ge 3$."
                    }
                ],
                Exercises =
                [
                    new()
                    {
                        Level = "Cơ bản",
                        Problem = "Rút gọn biểu thức $A = 3\\sqrt{12} - 2\\sqrt{27} + \\sqrt{48}$.",
                        Hint = "Đưa tất cả các căn về cùng căn đồng dạng $\\sqrt{3}$ "
                            + "($12 = 4 \\cdot 3$; $27 = 9 \\cdot 3$; $48 = 16 \\cdot 3$).",
                        Solution = "$A = 3 \\cdot 2\\sqrt{3} - 2 \\cdot 3\\sqrt{3} + 4\\sqrt{3} "
                            + "= 6\\sqrt{3} - 6\\sqrt{3} + 4\\sqrt{3} = 4\\sqrt{3}$."
                    }
                ]
            });

    private static MathStudyCardSeedPack.CardSeedTemplate BuildGrade9VieteCard() =>
        new(
            "toan9-he-thuc-viete",
            "Lớp 9",
            "Phương trình bậc hai",
            "Công thức nghiệm & Hệ thức Viète",
            "Công thức biệt thức Delta, nhẩm nghiệm nhanh và biến đổi đối xứng theo tổng – tích hai nghiệm Viète.",
            "\\Delta = b^2 - 4ac   |   x_1 + x_2 = \\frac{-b}{a}, \\; x_1 \\cdot x_2 = \\frac{c}{a}",
            new StudyCardContentPayload
            {
                Formulas =
                [
                    new()
                    {
                        Name = "1. Biệt thức Delta & Nghiệm phương trình $ax^2 + bx + c = 0$ ($a \\neq 0$)",
                        Expression = "\\Delta = b^2 - 4ac > 0 \\Rightarrow x_{1,2} = \\frac{-b \\pm \\sqrt{\\Delta}}{2a}",
                        Note = "Nếu $\\Delta = 0$: nghiệm kép $x_1 = x_2 = \\frac{-b}{2a}$. Nếu $\\Delta < 0$: phương trình vô nghiệm."
                    },
                    new()
                    {
                        Name = "2. Hệ thức Viète (Khi $\\Delta \\ge 0$)",
                        Expression = "S = x_1 + x_2 = \\frac{-b}{a}   |   P = x_1 \\cdot x_2 = \\frac{c}{a}",
                        Note = "Biến đổi hay gặp trong đề thi vào 10: $x_1^2 + x_2^2 = (x_1 + x_2)^2 - 2x_1x_2 = S^2 - 2P$."
                    }
                ],
                Examples =
                [
                    new()
                    {
                        Problem = "Ví dụ: Cho phương trình $x^2 - 5x + 3 = 0$. Không giải phương trình, hãy tính $M = x_1^2 + x_2^2$.",
                        Solution = "Ta có $\\Delta = (-5)^2 - 4 \\cdot 1 \\cdot 3 = 13 > 0$ nên phương trình có 2 nghiệm $x_1, x_2$.\n"
                            + "Theo hệ thức Viète: $x_1 + x_2 = 5$ và $x_1 x_2 = 3$.\n"
                            + "Vậy $M = (x_1 + x_2)^2 - 2x_1 x_2 = 5^2 - 2 \\cdot 3 = 19$."
                    }
                ],
                Quizzes =
                [
                    new()
                    {
                        Question = "Phương trình $2x^2 - 7x + 5 = 0$ có hai nghiệm là:",
                        Options =
                        [
                            "$x_1 = 1; x_2 = \\frac{5}{2}$",
                            "$x_1 = -1; x_2 = \\frac{-5}{2}$",
                            "$x_1 = 1; x_2 = \\frac{-5}{2}$",
                            "$x_1 = 2; x_2 = 5$"
                        ],
                        CorrectIndex = 0,
                        Explanation = "Nhẩm nhanh $a + b + c = 2 + (-7) + 5 = 0$ nên phương trình có một nghiệm "
                            + "$x_1 = 1$ và nghiệm còn lại $x_2 = \\frac{c}{a} = \\frac{5}{2}$."
                    }
                ],
                Exercises =
                [
                    new()
                    {
                        Level = "Luyện thi vào 10",
                        Problem = "Tìm tham số $m$ để phương trình $x^2 - 4x + m - 1 = 0$ có hai nghiệm "
                            + "$x_1, x_2$ thỏa mãn $x_1^2 + x_2^2 = 10$.",
                        Hint = "Bước 1: Tìm điều kiện $\\Delta' \\ge 0$ để có nghiệm. "
                            + "Bước 2: Thay $x_1 + x_2 = 4$ và $x_1 x_2 = m - 1$ vào $S^2 - 2P = 10$.",
                        Solution = "Điều kiện có nghiệm: $\\Delta' = (-2)^2 - (m - 1) = 5 - m \\ge 0 \\Leftrightarrow m \\le 5$.\n"
                            + "Theo Viète: $x_1 + x_2 = 4$; $x_1 x_2 = m - 1$.\n"
                            + "Ta có $x_1^2 + x_2^2 = 10 \\Leftrightarrow 4^2 - 2(m - 1) = 10 "
                            + "\\Leftrightarrow 2(m - 1) = 6 \\Leftrightarrow m = 4$ (thỏa mãn $m \\le 5$)."
                    }
                ]
            });
}
