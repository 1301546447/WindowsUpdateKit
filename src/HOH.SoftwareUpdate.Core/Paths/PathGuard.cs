using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HOH.SoftwareUpdate.Core.Paths
{
    public sealed class PathValidationResult
    {
        public bool IsValid { get; private set; }
        public string Error { get; private set; }

        public static PathValidationResult Ok()
        {
            return new PathValidationResult { IsValid = true };
        }

        public static PathValidationResult Fail(string error)
        {
            return new PathValidationResult { IsValid = false, Error = error };
        }
    }

    public static class PathGuard
    {
        private static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        public static PathValidationResult ValidateEntryName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return PathValidationResult.Fail("文件名为空。");
            if (name == "." || name == "..") return PathValidationResult.Fail("文件名不能是 . 或 ..：" + name);
            if (name.IndexOf('\\') >= 0 || name.IndexOf('/') >= 0)
                return PathValidationResult.Fail("文件名不能包含路径分隔符：" + name);
            if (name.IndexOf(':') >= 0)
                return PathValidationResult.Fail("文件名不能包含冒号：" + name);
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return PathValidationResult.Fail("文件名包含非法字符：" + name);
            if (name.EndsWith(".", StringComparison.Ordinal) || name.EndsWith(" ", StringComparison.Ordinal))
                return PathValidationResult.Fail("文件名不能以点或空格结尾：" + name);
            var stem = name;
            int dot = stem.IndexOf('.');
            if (dot >= 0) stem = stem.Substring(0, dot);
            if (ReservedNames.Contains(stem))
                return PathValidationResult.Fail("文件名是 Windows 保留设备名：" + name);
            if (name.Length > 255)
                return PathValidationResult.Fail("文件名过长：" + name);
            return PathValidationResult.Ok();
        }

        public static string NormalizeRoot(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("根目录为空。", "root");
            var full = Path.GetFullPath(root);
            if (!full.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                full += Path.DirectorySeparatorChar;
            return full;
        }

        public static PathValidationResult ValidateRelativeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return PathValidationResult.Fail("文件路径为空。");
            foreach (var segment in name.Split('/'))
            {
                var validation = ValidateEntryName(segment);
                if (!validation.IsValid) return validation;
            }
            return PathValidationResult.Ok();
        }

        public static string RelativeName(string root, string path)
        {
            var normalizedRoot = NormalizeRoot(root);
            var full = Path.GetFullPath(path);
            if (!full.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("路径越界：" + path);
            EnsureNoReparsePoints(Path.GetPathRoot(full), full);
            return full.Substring(normalizedRoot.Length).Replace(Path.DirectorySeparatorChar, '/');
        }

        public static string ResolveUnderRoot(string root, string relativeName)
        {
            var validation = ValidateRelativeName(relativeName);
            if (!validation.IsValid) throw new InvalidOperationException(validation.Error);

            var normalizedRoot = NormalizeRoot(root);
            var candidate = Path.GetFullPath(Path.Combine(normalizedRoot, relativeName));
            if (!candidate.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("路径越界：" + relativeName);
            return candidate;
        }

        public static bool IsLocalFixedPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root) || root.Length < 2 || root[1] != ':') return false;
            try
            {
                var drive = new DriveInfo(root);
                return drive.DriveType == DriveType.Fixed;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (IOException)
            {
                return false;
            }
        }

        public static bool IsReparsePoint(string path)
        {
            try
            {
                var attributes = File.GetAttributes(path);
                return (attributes & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                return false;
            }
        }

        public static void EnsureNoReparsePoints(string root, string targetPath)
        {
            var normalizedRoot = NormalizeRoot(root);
            var full = Path.GetFullPath(targetPath);
            if (!full.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("路径越界：" + targetPath);

            var relative = full.Substring(normalizedRoot.Length);
            var parts = relative.Split(new[] { Path.DirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            var current = normalizedRoot;
            foreach (var part in parts)
            {
                current = Path.Combine(current, part);
                if (IsReparsePoint(current))
                    throw new InvalidOperationException("路径包含重解析点：" + current);
            }
        }

        public static void EnsureAllowedNames(IEnumerable<string> actualNames, IEnumerable<string> allowedNames)
        {
            var allowed = new HashSet<string>(allowedNames ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in actualNames ?? Enumerable.Empty<string>())
            {
                var validation = ValidateEntryName(name);
                if (!validation.IsValid) throw new InvalidOperationException(validation.Error);
                if (!seen.Add(name)) throw new InvalidOperationException("文件名重复（不区分大小写）：" + name);
                if (!allowed.Contains(name)) throw new InvalidOperationException("文件不在允许名单中：" + name);
            }
        }
    }
}
