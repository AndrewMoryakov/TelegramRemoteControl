namespace TelegramRemoteControl.Agent.Helpers;

public static class PathValidator
{
    /// <summary>
    /// Нормализует путь (разрешает ../, symlinks/junctions) и проверяет, что он находится внутри rootPath (если задан).
    /// Возвращает null если путь невалиден или выходит за пределы разрешённого корня.
    /// </summary>
    public static string? Normalize(string path, string? rootPath = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        if (path.Contains('\0'))
            return null;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch
        {
            return null;
        }

        // Resolve the real path (following symlinks/junctions) so that a link located
        // inside the root which points outside the root is caught by the containment check.
        // The returned path is still based on the canonical input path; the resolved value
        // is only used for the StartsWith comparison below.
        var resolvedPath = ResolveRealPath(fullPath);

        if (!string.IsNullOrWhiteSpace(rootPath))
        {
            string normalizedRoot;
            try
            {
                normalizedRoot = Path.GetFullPath(rootPath);
            }
            catch
            {
                return null;
            }

            // Resolve the root too, so the comparison is link-vs-link consistent.
            var resolvedRoot = ResolveRealPath(normalizedRoot);

            var rootTrimmed = resolvedRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var rootWithSep = rootTrimmed + Path.DirectorySeparatorChar;

            var matchesRootItself = resolvedPath.Equals(rootTrimmed, StringComparison.OrdinalIgnoreCase);
            var matchesChild = resolvedPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);
            if (!matchesRootItself && !matchesChild)
                return null;
        }

        return fullPath;
    }

    /// <summary>
    /// Возвращает реальный путь, разрешая symlinks/junctions. Если путь ещё не существует,
    /// разрешает ближайший существующий родительский каталог и дописывает оставшиеся сегменты.
    /// При ошибке ввода-вывода возвращает исходный канонический путь (не "открывается" наружу).
    /// </summary>
    private static string ResolveRealPath(string fullPath)
    {
        try
        {
            if (File.Exists(fullPath))
            {
                var target = new FileInfo(fullPath).ResolveLinkTarget(returnFinalTarget: true);
                return target?.FullName ?? fullPath;
            }

            if (Directory.Exists(fullPath))
            {
                var target = new DirectoryInfo(fullPath).ResolveLinkTarget(returnFinalTarget: true);
                return target?.FullName ?? fullPath;
            }

            // Path does not exist yet (e.g. an upload target to be created). Walk up to the
            // nearest existing ancestor, resolve its real path, then re-append the remaining
            // segments so a junction in the ancestor chain is still followed.
            var current = fullPath;
            var remaining = new List<string>();

            while (true)
            {
                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || parent == current)
                {
                    // Reached a root with no existing ancestor; nothing to resolve.
                    return fullPath;
                }

                var name = Path.GetFileName(current);
                if (!string.IsNullOrEmpty(name))
                    remaining.Add(name);

                current = parent;

                if (Directory.Exists(current))
                {
                    var target = new DirectoryInfo(current).ResolveLinkTarget(returnFinalTarget: true);
                    var resolvedBase = target?.FullName ?? current;

                    remaining.Reverse();
                    var rebuilt = resolvedBase;
                    foreach (var segment in remaining)
                        rebuilt = Path.Combine(rebuilt, segment);

                    return rebuilt;
                }
            }
        }
        catch
        {
            // Transient IO/permission error: fall back to the canonical path rather than
            // failing open. Caller still enforces containment against this value.
            return fullPath;
        }
    }
}
