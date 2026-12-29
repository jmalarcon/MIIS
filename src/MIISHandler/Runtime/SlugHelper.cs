using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MIISHandler.Runtime
{
    /// <summary>
    /// Converts arbitrary taxonomy labels (tags, categories) into deterministic, URL- and filename-safe slugs
    /// shared across IIS URL Rewrite matching and CLI static file emission.
    /// </summary>
    public static class SlugHelper
    {
        /// <summary>
        /// Produces a lowercase ASCII slug from <paramref name="value"/>: decomposes and strips diacritics,
        /// replaces runs of non-alphanumeric characters with a single hyphen (<c>-</c>), and trims outer hyphens.
        /// Falls back to a deterministic short hash (<c>item-xxxxxxxx</c>) if no ASCII alphanumeric characters remain.
        /// </summary>
        /// <param name="value">Raw tag or category name.</param>
        /// <returns>URL- and filename-safe slug, or an empty string if <paramref name="value"/> is null or whitespace.</returns>
        public static string Slugify(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            string trimmed = value.Trim();
            string decomposed = trimmed.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            bool lastWasHyphen = false;

            for (int i = 0; i < decomposed.Length; i++)
            {
                char ch = decomposed[i];
                UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(ch);
                if (cat == UnicodeCategory.NonSpacingMark)
                    continue;

                char lower = char.ToLowerInvariant(ch);
                if ((lower >= 'a' && lower <= 'z') || (lower >= '0' && lower <= '9'))
                {
                    sb.Append(lower);
                    lastWasHyphen = false;
                }
                else if (sb.Length > 0 && !lastWasHyphen)
                {
                    sb.Append('-');
                    lastWasHyphen = true;
                }
            }

            string slug = sb.ToString().Trim('-');
            if (slug.Length > 0)
                return slug;

            // Deterministic fallback so distinct non-ASCII labels (e.g. CJK or symbols like "C++"/"#") never collide.
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(trimmed.ToLowerInvariant()));
                var hex = new StringBuilder("item-", 13);
                for (int i = 0; i < 4; i++)
                    hex.Append(hash[i].ToString("x2"));
                return hex.ToString();
            }
        }
    }
}
