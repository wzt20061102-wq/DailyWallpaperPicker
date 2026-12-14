// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DailyWallpaperPicker
{
    // Only the numeric summary of a bounded, locally decoded poster is used for
    // comparisons. No desktop capture, model download or online inference.
    internal static class VisualRanking
    {
        // Luma, saturation, two opponent colours, contrast, edges, four quadrants.
        private static readonly double[] Weights = { .20, .12, .15, .15, .08, .10, .05, .05, .05, .05 };

        internal static double[] Analyze(string localThumbnailPath)
        {
            if (String.IsNullOrWhiteSpace(localThumbnailPath)) return null;
            try
            {
                string path = Path.GetFullPath(localThumbnailPath);
                if (path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
                CacheStore.NoLinkedAncestors(path);
                return Describe(CoverAnimation.Load(path).Poster);
            }
            catch (InvalidDataException) { return null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (System.Runtime.InteropServices.COMException) { return null; }
        }

        private static double[] Describe(BitmapSource poster)
        {
            if (poster.Format != PixelFormats.Bgra32)
                poster = new FormatConvertedBitmap(poster, PixelFormats.Bgra32, null, 0);
            int width = Math.Min(40, poster.PixelWidth), height = Math.Min(40, poster.PixelHeight);
            var row = new byte[poster.PixelWidth * 4];
            var above = Enumerable.Repeat(-1.0, width).ToArray();
            var features = new double[Weights.Length];
            var counts = new int[4];
            int count = 0, edges = 0;
            for (int y = 0; y < height; y++)
            {
                int sourceY = (2 * y + 1) * poster.PixelHeight / (2 * height);
                poster.CopyPixels(new Int32Rect(0, sourceY, poster.PixelWidth, 1), row, row.Length, 0);
                double left = -1;
                for (int x = 0; x < width; x++)
                {
                    int i = 4 * ((2 * x + 1) * poster.PixelWidth / (2 * width));
                    if (row[i + 3] < 64) { left = above[x] = -1; continue; }
                    double r = row[i + 2] / 255.0, g = row[i + 1] / 255.0, b = row[i] / 255.0;
                    double luma = .2126 * r + .7152 * g + .0722 * b;
                    double peak = Math.Max(r, Math.Max(g, b));
                    features[0] += luma;
                    features[1] += (peak - Math.Min(r, Math.Min(g, b))) / Math.Max(peak, .1);
                    // Continuous opponent axes avoid a discontinuity where hue wraps at red.
                    features[2] += .5 + .5 * (r - g);
                    features[3] += .5 + .5 * (b - (r + g) / 2);
                    features[4] += luma * luma;
                    if (left >= 0) { features[5] += Math.Abs(luma - left); edges++; }
                    if (above[x] >= 0) { features[5] += Math.Abs(luma - above[x]); edges++; }
                    left = above[x] = luma;
                    int area = (2 * y >= height ? 2 : 0) + (2 * x >= width ? 1 : 0);
                    features[6 + area] += luma;
                    counts[area]++;
                    count++;
                }
            }
            if (count == 0) return null;
            for (int i = 0; i < 4; i++) features[i] /= count;
            features[4] = 2 * Math.Sqrt(Math.Max(0, features[4] / count - features[0] * features[0]));
            features[5] /= Math.Max(1, edges);
            for (int i = 0; i < 4; i++)
                features[6 + i] = counts[i] == 0 ? features[0] : features[6 + i] / counts[i];
            for (int i = 0; i < features.Length; i++) features[i] = Math.Round(Math.Min(1, features[i]), 4);
            return features;
        }

        internal static List<Candidate> Shortlist(List<Candidate> eligible, string pool,
            RecommendationFeedback feedback, AppState snapshot, int limit)
        {
            // Eligibility, size, exclusions and repeat checks have already run at
            // this boundary. Never fetch a cover for an explicitly rejected item.
            var unique = eligible.Where(feedback.Allows).GroupBy(c => c.Id).Select(g => g.First());
            return RecommendationSelector.Ordered(unique, pool, feedback, snapshot, true).Take(limit).ToList();
        }

        private static bool HasVisual(Candidate item)
        {
            var v = item == null ? null : item.Visual;
            return v != null && v.Length == Weights.Length && v.All(x => x >= 0 && x <= 1);
        }

        private static double Distance(Candidate a, Candidate b)
        {
            double sum = 0;
            for (int i = 0; i < Weights.Length; i++)
            {
                double gap = a.Visual[i] - b.Visual[i];
                sum += Weights[i] * gap * gap;
            }
            return Math.Sqrt(sum);
        }

        // Compare against actual examples, avoiding an artificial average between
        // unrelated styles. Nearby examples matter most for a varied collection.
        private static double Score(Candidate item, string pool, List<Candidate> history, List<Candidate> group)
        {
            double groupGap = group.Count == 0 ? 0 : group.Min(other => Distance(item, other));
            double gap = history.Count == 0 ? groupGap :
                history.Select(other => Distance(item, other)).OrderBy(d => d).Take(2).Average();
            if (pool == "newest") return -Math.Abs(gap - .20) + .25 * Math.Min(groupGap, .25);
            if (pool == "classic") return group.Count == 0 ? gap : .45 * gap + .55 * groupGap;
            return -gap;
        }

        internal static Candidate Pick(List<Candidate> shortlist, string pool, RecommendationFeedback feedback,
            AppState snapshot, List<Candidate> previous)
        {
            var candidates = shortlist.Where(c => feedback.Allows(c) && !previous.Any(x => x.Id == c.Id)).ToList();
            if (candidates.Count < 2) return candidates.FirstOrDefault();
            var group = previous.Where(HasVisual).ToList();
            var history = snapshot.Choices.Where(c => c != null).Select(c => c.Item).Where(HasVisual).Take(20)
                .Concat(snapshot.Favorites.Where(HasVisual).Take(20))
                .Where(feedback.Allows).GroupBy(c => c.Id).Select(g => g.First()).ToList();
            if (history.Count == 0 && (group.Count == 0 || pool == "popular")) return candidates[0];

            // Missing features are unknown, never zero (a fake black poster).
            // Compare only within the front runner's screen fit and feedback band.
            Candidate first = candidates[0];
            double aspect = RecommendationSelector.AspectRank(first), penalty = feedback.Penalty(first);
            if (!HasVisual(first)) return first;
            return candidates.Select((item, index) => new { item, index })
                .Where(x => HasVisual(x.item) && RecommendationSelector.AspectRank(x.item) == aspect &&
                    feedback.Penalty(x.item) <= penalty)
                .OrderByDescending(x => Score(x.item, pool, history, group) - .025 * x.index)
                .First().item;
        }
    }
}
