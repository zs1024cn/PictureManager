//git reset --hard <commit-hash>
//Core\FileUtility.cs
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace PictureManager
{
    /// <summary>
    /// 文件/图像工具类。
    /// 拆分后：
    /// - HTML 生成 → File.ImageHtml.cs
    /// - 图像处理 → File.ImageProcessing.cs
    /// - 人脸马赛克 → File.ImageMask.cs
    /// - 缩放/重建 → File.ImageResize.cs
    /// - 删除队列 → File.FileDeletion.cs
    /// </summary>
    public partial class FileUtility
    {
        private static readonly Random Random = new Random();
        private static bool _cursorVisible = true;

        // ========== 图片读取 ==========

        public static Bitmap ReadPictureToBitmap(string file)
        {
            return ReadPictureToImage(file) as Bitmap;
        }

        public static Image ReadPictureToImage(string file, int size = -1)
        {
            if (string.IsNullOrEmpty(file)) return null;

            try
            {
                // 全尺寸路径（ReadPictureToBitmap 用）：OpenCV 失败时退回 GDI+
                if (size <= 0)
                {
                    byte[] raw = File.ReadAllBytes(file);

                    using (var src = Cv2.ImDecode(raw, ImreadModes.Color))
                    {
                        if (src != null && !src.Empty())
                        {
                            byte[] data = src.ImEncode(".jpg");
                            using (var ms = new MemoryStream(data))
                            {
                                try { return new Bitmap(ms); }
                                catch { }
                            }
                        }
                    }

                    try
                    {
                        using (var ms = new MemoryStream(raw))
                        using (var img = Image.FromStream(ms, false, false))
                        {
                            Debug.WriteLine($"[Img] OpenCV 失败，已用 GDI+ 兜底: {file}");
                            return new Bitmap(img);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[Img] 两种解码都失败: {file} / {ex.Message}");
                        return null;
                    }
                }

                // 缩略图：先按 1/2 降分辨率解码，太小再全量解一次，最后用 GDI+ 兜底
                // 读取加 3 次重试：文件可能被杀毒/索引/移动队列短暂占用
                byte[] bytes = null;
                for (int attempt = 0; attempt < 3 && bytes == null; attempt++)
                {
                    try
                    {
                        bytes = File.ReadAllBytes(file);
                    }
                    catch (Exception ex)
                    {
                        if (attempt == 2)
                        {
                            Debug.WriteLine($"[Thumb] 读取失败: {file} / {ex.GetType().Name}: {ex.Message}");
                            return null;
                        }
                        System.Threading.Thread.Sleep(30);
                    }
                }

                Image bmp = DecodeThumbnail(bytes, size, true);
                if (bmp != null) return bmp;

                bmp = DecodeThumbnail(bytes, size, false);
                if (bmp != null) return bmp;

                bmp = DecodeThumbnailGdi(bytes, size);
                if (bmp != null)
                {
                    Debug.WriteLine($"[Thumb] OpenCV 失败，已用 GDI+ 兜底: {file}");
                    return bmp;
                }

                Debug.WriteLine($"[Thumb] 两种解码都失败: {file}");
                return null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Thumb] ReadPictureToImage 失败: {file} / {ex.GetType().Name}: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// 缩略图解码。reduced=true 用 1/2 分辨率解码（JPEG 解码量降到 1/4）；
        /// 结果比目标还小时返回 null，由调用方改用全量解码。
        /// </summary>
        private static Image DecodeThumbnail(byte[] bytes, int size, bool reduced)
        {
            try
            {
                var mode = reduced ? ImreadModes.ReducedColor2 : ImreadModes.Color;

                using (var src = Cv2.ImDecode(bytes, mode))
                {
                    if (src == null || src.Empty()) return null;

                    if (reduced && Math.Max(src.Width, src.Height) < size)
                        return null;

                    using (var resized = new Mat())
                    {
                        int w, h;
                        if (src.Width > src.Height) { w = size; h = (int)(src.Height * (size / (double)src.Width)); }
                        else { h = size; w = (int)(src.Width * (size / (double)src.Height)); }
                        Cv2.Resize(src, resized, new OpenCvSharp.Size(w, h));
                        return OpenCvSharp.Extensions.BitmapConverter.ToBitmap(resized);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Thumb] OpenCV 解码失败(reduced={reduced}, size={size}): {ex.Message}");
                return null;
            }
        }
        /// <summary>
        /// GDI+ 兜底解码：OpenCV 解不了/失败时再试一次。
        /// </summary>
        private static Image DecodeThumbnailGdi(byte[] bytes, int size)
        {
            try
            {
                using (var ms = new MemoryStream(bytes))
                using (var img = Image.FromStream(ms, false, false))
                {
                    int w, h;
                    if (img.Width >= img.Height)
                    {
                        w = size;
                        h = Math.Max(1, (int)(img.Height * (size / (double)img.Width)));
                    }
                    else
                    {
                        h = size;
                        w = Math.Max(1, (int)(img.Width * (size / (double)img.Height)));
                    }

                    var bmp = new Bitmap(w, h);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                        g.DrawImage(img, 0, 0, w, h);
                    }
                    return bmp;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Thumb] GDI 解码失败: {ex.Message}");
                return null;
            }
        }
        // ========== 光标控制 ==========

        public static void ShowCursor()
        {
            if (!_cursorVisible)
            {
                Cursor.Show();
                _cursorVisible = true;
            }
        }

        public static void HideCursor()
        {
            if (_cursorVisible)
            {
                Cursor.Hide();
                _cursorVisible = false;
            }
        }

        // ========== 日志 ==========

        public static void LogMethod(string msg, [System.Runtime.CompilerServices.CallerMemberName] string method = "")
        {
            Debug.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {method}: {msg}");
        }

        // ========== 文件名处理 ==========

        public static string FixName(string name, int maxLen)
        {
            if (string.IsNullOrEmpty(name)) return name;
            name = RemoveEmoji(name);
            string clean = name;
            string[] markers = { " - 技術討論區", " - 新時代的我們", " - 達蓋爾的旗幟", " _ 草榴社區", " - t66y.com" };
            foreach (var m in markers)
            {
                int idx = clean.IndexOf(m);
                if (idx >= 0) clean = clean.Substring(0, idx);
            }
            clean = clean.TrimEnd(' ', '_', '-');

            if (clean.Length > maxLen)
                clean = clean.Substring(0, maxLen);

            if (clean == name) return name;
            return clean + "_" + (char)Random.Next(0x4E00, 0x9FFF + 1);
        }

        public static string RemoveEmoji(string name)
        {
            int lastUnderscore = name.LastIndexOf('_');
            if (lastUnderscore > 0 && lastUnderscore == name.Length - 2)
            {
                char lastChar = name[name.Length - 1];
                if (lastChar >= 0x4E00 && lastChar <= 0x9FFF)
                    name = name.Substring(0, lastUnderscore);
            }

            var sb = new StringBuilder();
            foreach (char c in name)
            {
                int code = (int)c;
                if (code >= 0x1F300 && code <= 0x1F9FF) continue;
                if (code >= 0x2600 && code <= 0x27BF) continue;
                if (code >= 0xFE00 && code <= 0xFE0F) continue;
                if (code == 0x200D) continue;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        // ========== 文件类型判断 ==========

        private static readonly HashSet<string> _imageExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".gif", ".webp",
            ".bmp", ".dib", ".rle", ".tif", ".tiff", ".ico", ".wdp", ".jxr"
        };

        private static readonly HashSet<string> _videoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mpg", ".avi", ".m4v", ".m4a", ".mov", ".mkv", ".wmv", ".ts", ".m2ts",
            ".webm", ".3gp", ".flv", ".vob", ".ogv", ".mp3", ".wav", ".flac", ".ogg",
            ".wma", ".aac", ".opus"
        };

        private static readonly HashSet<string> _textExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".txt", ".html", ".htm"
        };

        public static bool IsImageFile(string ext)
        {
            return !string.IsNullOrEmpty(ext) && _imageExts.Contains(ext);
        }

        public static bool IsVideoFile(string ext)
        {
            return !string.IsNullOrEmpty(ext) && _videoExts.Contains(ext);
        }

        public static bool IsTextFile(string ext)
        {
            return !string.IsNullOrEmpty(ext) && _textExts.Contains(ext);
        }
        // ========== 格式化 ==========

        public static string FormatFileSize(long bytes)
        {
            string[] sizes = { "B", "KB", "MB", "GB", "TB" };
            double len = bytes;
            int order = 0;

            while (len >= 1024 && order < sizes.Length - 1)
            {
                order++;
                len = len / 1024;
            }

            return $"{len:0.##} {sizes[order]}";
        }

        // ========== 系统操作 ==========

        public static void ExploreDirectory(string directory)
        {
            Process.Start(new ProcessStartInfo { FileName = directory, UseShellExecute = true });
        }

        public static void UnblockFile(string filePath)
        {
            string zoneIdentifier = filePath + ":Zone.Identifier";
            try
            {
                if (File.Exists(zoneIdentifier))
                {
                    File.Delete(zoneIdentifier);
                }
            }
            catch
            {
            }
        }

        public static float GetDiskUsage(string driveLetter)
        {
            try
            {
                using (var diskCounter = new PerformanceCounter("LogicalDisk", "% Disk Time", $"{driveLetter}:"))
                {
                    diskCounter.NextValue();
                    Thread.Sleep(100);
                    return diskCounter.NextValue();
                }
            }
            catch
            {
                return 50;
            }
        }

        // ========== 相对路径 ==========

        public static string GetRelativePath(string fullPath)
        {
            string root = Path.GetPathRoot(fullPath);
            string relative = fullPath.Substring(root.Length);

            int firstSlash = relative.IndexOf('\\');
            if (firstSlash >= 0 && firstSlash < relative.Length - 1)
                return relative.Substring(firstSlash + 1);

            return "";
        }
    }
}