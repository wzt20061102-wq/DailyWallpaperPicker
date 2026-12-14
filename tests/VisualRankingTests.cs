// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DailyWallpaperPicker
{
    public static partial class SelfTests
    {
        private static double[] VisualFixture(string root, string name, Func<int, int, Color> color)
        {
            var pixels = new byte[16 * 16 * 4];
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                {
                    Color p = color(x, y);
                    int i = (16 * y + x) * 4;
                    pixels[i] = p.B; pixels[i + 1] = p.G; pixels[i + 2] = p.R; pixels[i + 3] = p.A;
                }
            string path = Path.Combine(root, name + ".img");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, pixels, 64)));
            using (var stream = File.Create(path)) encoder.Save(stream);
            return VisualRanking.Analyze(path);
        }

        private static Candidate VisualCard(string id, double[] visual, string topic)
        {
            return new Candidate { Id = id, Visual = visual, FileSize = 100,
                Tags = new[] { "Everyone", "Scene", "Dynamic resolution", topic } };
        }

        private static void RunVisualRankingTests(List<TestResult> results, string fixtureRoot)
        {
            string root = Path.Combine(fixtureRoot, "visual-ranking");
            Directory.CreateDirectory(root);
            Check(results, "visual_features_distinguish_hue_texture_composition_and_brightness", delegate
            {
                var red = VisualFixture(root, "red", (x, y) => Colors.Red);
                var blue = VisualFixture(root, "blue", (x, y) => Colors.Blue);
                var noise = VisualFixture(root, "checker", (x, y) => (x + y) % 2 == 0 ? Colors.Black : Colors.White);
                var split = VisualFixture(root, "split", (x, y) => x < 8 ? Colors.Black : Colors.White);
                Require(red.Length == 10 && red.All(v => v >= 0 && v <= 1), "封面描述应为定长、范围可控的摘要。");
                Require(red[1] > .95 && blue[3] > red[3] && split[1] == 0, "色调或饱和度失真。");
                Require(split[0] == noise[0] && split[4] > .95 && split[5] < noise[5], "缺少明暗分布或纹理区分。");
                Require(split[6] < split[7] && noise[6] == noise[7], "亮度相同的局部构图被混为一谈。");
                return new { features = red.Length, structure = true };
            });
            Check(results, "visual_missing_corrupt_empty_and_oversized_covers_stay_unknown", delegate
            {
                string file = Path.Combine(root, "invalid.img");
                Require(VisualRanking.Analyze(null) == null && VisualRanking.Analyze(file) == null, "缺失封面应保留未知值。");
                File.WriteAllText(file, "GIF89a-corrupt");
                Require(VisualRanking.Analyze(file) == null, "损坏图像参与了排序。");
                WriteCoverGif(file, 4097, 1, new[] { CoverFrame(1, 1, 2, 5) });
                Require(VisualRanking.Analyze(file) == null, "视觉分析绕开了已有解码上限。");
                Require(VisualFixture(root, "empty", (x, y) => Colors.Transparent) == null, "透明封面错误建模。");
                return new { rejected = 5 };
            });
            Check(results, "visual_history_guides_three_distinct_pools_without_mutating_profile", delegate
            {
                var dark = VisualFixture(root, "dark", (x, y) => Colors.Black);
                var medium = VisualFixture(root, "mid", (x, y) => Color.FromRgb(80, 80, 80));
                var bright = VisualFixture(root, "bright", (x, y) => Colors.White);
                var cards = new List<Candidate> { VisualCard("1", medium, "Nature"), VisualCard("2", bright, "Nature"), VisualCard("3", dark, "Nature") };
                var state = new AppState();
                state.Choices.Add(new Choice { Item = VisualCard("9", dark, "Nature") });
                state = Json.Decode<AppState>(Json.Encode(state));
                string before = Json.Encode(state);
                var group = new List<Candidate>();
                var feedback = new RecommendationFeedback();
                foreach (var pool in new[] { "popular", "newest", "classic" })
                    group.Add(VisualRanking.Pick(cards, pool, feedback, state, group));
                Require(group.Select(c => c.Id).SequenceEqual(new[] { "3", "1", "2" }), "贴近口味、适度探索和拉开风格没有形成区别。");
                Require(Json.Encode(state) == before, "仅排序不能改变用户偏好。");
                state.Favorites.Add(state.Choices[0].Item);
                state.Choices.Clear();
                Require(VisualRanking.Pick(cards, "popular", feedback, state, new List<Candidate>()) == cards[2], "收藏未参与偏好。");
                return new { roles = 3, favorites = true };
            });
            Check(results, "visual_cold_start_uses_workshop_order_and_diverse_group", delegate
            {
                var state = new AppState();
                var feedback = new RecommendationFeedback();
                var group = new List<Candidate>();
                var cards = new List<Candidate> { VisualCard("10", null, "Nature"), VisualCard("11", null, "Nature") };
                cards[1].CreatedUtc = 42;
                var latest = VisualRanking.Shortlist(cards, "newest", feedback, state, 3);
                Require(VisualRanking.Pick(latest, "newest", feedback, state, group) == cards[1], "缺图时没有保留新作顺序。");
                cards[0].Visual = new double[10];
                cards[1].Visual = Enumerable.Repeat(1.0, 10).ToArray();
                Require(VisualRanking.Pick(cards, "popular", feedback, state, group) == cards[0], "无历史时偏离了基础排序。");
                group.Add(VisualCard("12", new double[10], "Nature"));
                Require(VisualRanking.Pick(cards, "classic", feedback, state, group) == cards[1], "未利用同组作品避免相似构图。");
                cards[0].Visual[0] = Double.NaN;
                Require(VisualRanking.Pick(cards, "classic", feedback, state, group) == cards[0], "无效视觉数据应回退为基础排序。");
                return new { coldStart = true, invalidDataFallback = true };
            });
            Check(results, "visual_reordering_preserves_dislikes_fit_and_shortlist_limit", delegate
            {
                var state = new AppState();
                var feedback = new RecommendationFeedback();
                var rejected = VisualCard("20", new double[10], "Nature");
                feedback.Record(rejected, DateTime.UtcNow);
                var lessWanted = VisualCard("21", new double[10], "Nature");
                var unknownAspect = VisualCard("22", new double[10], "Space");
                unknownAspect.Tags = new[] { "Everyone", "Scene", "Space" };
                var good = VisualCard("23", Enumerable.Repeat(1.0, 10).ToArray(), "Space");
                var cards = new List<Candidate> { rejected, lessWanted, lessWanted, unknownAspect, good };
                var list = VisualRanking.Shortlist(cards, "popular", feedback, state, 3);
                Require(list.Count == 3 && list.Distinct().Count() == 3 && !list.Contains(rejected), "封面候选未排重或遗漏明确反馈。");
                state.Favorites.Add(VisualCard("25", new double[10], "Space"));
                Require(VisualRanking.Pick(list, "popular", feedback, state, new List<Candidate>()) == good, "相似度绕过了屏幕或题材偏好。");
                Require(VisualRanking.Shortlist(cards, "classic", feedback, state, 1).Count == 1, "超出候选数量上限。");
                return new { bounded = true, preserved = true };
            });
        }
    }
}
