using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace WashGo.Application.Features.FileApplication.Services
{
    /// <summary>Vị trí lưu ảnh upload và kiểm tra URL ảnh mà client gửi lại.</summary>
    public static class UploadStorage
    {
        public const string RequestPath = "/uploads";
        public const long MaxImageBytes = 5 * 1024 * 1024;
        public const int MaxImagesPerSubmission = 5;
        public const long MaxVideoBytes = 50 * 1024 * 1024;
        public const int MaxVideosPerSubmission = 2;

        private static readonly Regex UrlPattern =
            new(@"^/uploads/(?<owner>[0-9a-f]{32})/(?<file>[0-9a-f]{32}\.(jpg|png|webp))$", RegexOptions.Compiled);

        private static readonly Regex VideoUrlPattern =
            new(@"^/uploads/(?<owner>[0-9a-f]{32})/(?<file>[0-9a-f]{32}\.(mp4|webm|mov))$", RegexOptions.Compiled);

        public static string GetRoot(IConfiguration configuration) =>
            Path.GetFullPath(configuration["Storage:UploadPath"] ?? Path.Combine(AppContext.BaseDirectory, "uploads"));

        /// <summary>
        /// Chỉ chấp nhận ảnh do chính người dùng upload và còn tồn tại, để không gắn URL tùy ý hoặc ảnh của người khác.
        /// </summary>
        public static async Task<(string? Error, List<string> Urls)> ValidateOwnedImagesAsync(ObjectStorage storage, IEnumerable<string>? urls, Guid ownerId,
            int minCount)
        {
            var normalized = (urls ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().ToList();
            if (normalized.Count < minCount)
                return ("Vui lòng upload ít nhất 1 ảnh minh chứng.", normalized);
            if (normalized.Count > MaxImagesPerSubmission)
                return ($"Tối đa {MaxImagesPerSubmission} ảnh.", normalized);
            var owner = ownerId.ToString("N");
            foreach (var url in normalized)
            {
                var match = UrlPattern.Match(url);
                if (!match.Success || match.Groups["owner"].Value != owner ||
                    !await storage.ExistsAsync(owner + "/" + match.Groups["file"].Value))
                    return ("Ảnh đính kèm không hợp lệ; vui lòng upload lại.", normalized);
            }
            return (null, normalized);
        }

        /// <summary>Như ảnh: chỉ nhận video do chính người dùng upload qua /files/videos và còn tồn tại.</summary>
        public static async Task<(string? Error, List<string> Urls)> ValidateOwnedVideosAsync(ObjectStorage storage, IEnumerable<string>? urls, Guid ownerId)
        {
            var normalized = (urls ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().ToList();
            if (normalized.Count > MaxVideosPerSubmission)
                return ($"Tối đa {MaxVideosPerSubmission} video.", normalized);
            foreach (var url in normalized)
            {
                var key = OwnedVideoKey(url, ownerId);
                if (key == null || !await storage.ExistsAsync(key))
                    return ("Video đính kèm không hợp lệ; vui lòng upload lại.", normalized);
            }
            return (null, normalized);
        }

        internal static string? OwnedVideoKey(string? url, Guid ownerId)
        {
            if (url == null) return null;
            var match = VideoUrlPattern.Match(url);
            var owner = ownerId.ToString("N");
            return match.Success && match.Length == url.Length && match.Groups["owner"].Value == owner
                ? owner + "/" + match.Groups["file"].Value : null;
        }
    }
}
