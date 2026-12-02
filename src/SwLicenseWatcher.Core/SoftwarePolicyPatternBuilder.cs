using System.Text.RegularExpressions;

namespace SwLicenseWatcher.Core;

public enum SoftwarePolicyNameBuild
{
    Exact,
    Contains,
    Prefix,
    Suffix,
    Glob,
    Regex,
    OneOf
}

public enum SoftwarePolicyVersionBuild
{
    Any,
    Exact,
    Glob,
    AtLeast,
    AtMost,
    Below,
    Range,
    Raw
}

public static class SoftwarePolicyPatternBuilder
{
    public const int MaxProductPatternLength = 256;
    public const int MaxVersionPatternLength = 64;

    public static bool TryBuildProductPattern(
        SoftwarePolicyNameBuild kind,
        string? text,
        out string pattern,
        out string error)
    {
        pattern = string.Empty;
        switch (kind)
        {
            case SoftwarePolicyNameBuild.Exact:
                if (!TryLiteral(text, out var exact, out error))
                {
                    return false;
                }

                pattern = exact;
                return true;
            case SoftwarePolicyNameBuild.Contains:
                if (!TryLiteral(text, out var contains, out error))
                {
                    return false;
                }

                pattern = "*" + contains + "*";
                return Fits(pattern, MaxProductPatternLength, out error);
            case SoftwarePolicyNameBuild.Prefix:
                if (!TryLiteral(text, out var prefix, out error))
                {
                    return false;
                }

                pattern = prefix + "*";
                return Fits(pattern, MaxProductPatternLength, out error);
            case SoftwarePolicyNameBuild.Suffix:
                if (!TryLiteral(text, out var suffix, out error))
                {
                    return false;
                }

                pattern = "*" + suffix;
                return Fits(pattern, MaxProductPatternLength, out error);
            case SoftwarePolicyNameBuild.Glob:
                return TryGlob(text, out pattern, out error);
            case SoftwarePolicyNameBuild.Regex:
                return TryRegex(text, out pattern, out error);
            case SoftwarePolicyNameBuild.OneOf:
                return TryOneOf(text, out pattern, out error);
            default:
                error = "패턴 방식을 고르세요.";
                return false;
        }
    }

    public static bool TryBuildVersionPattern(
        SoftwarePolicyVersionBuild kind,
        string? first,
        string? second,
        out string? pattern,
        out string error)
    {
        pattern = null;
        switch (kind)
        {
            case SoftwarePolicyVersionBuild.Any:
                error = string.Empty;
                return true;
            case SoftwarePolicyVersionBuild.Exact:
                if (!TryVersionToken(first, out var exact, out error))
                {
                    return false;
                }

                pattern = exact;
                return Fits(pattern, MaxVersionPatternLength, out error);
            case SoftwarePolicyVersionBuild.Glob:
                var glob = first?.Trim() ?? string.Empty;
                if (glob.IndexOfAny(['*', '?']) < 0 || glob.StartsWith(SoftwarePolicyMatcher.RegexPrefix, StringComparison.Ordinal))
                {
                    error = "버전에 * 또는 ? 가 있는 와일드카드를 입력하세요.";
                    return false;
                }

                if (!SoftwarePolicyMatcher.TryValidateVersionPattern(glob, out _))
                {
                    error = "버전 와일드카드가 올바르지 않습니다.";
                    return false;
                }

                pattern = glob;
                return Fits(pattern, MaxVersionPatternLength, out error);
            case SoftwarePolicyVersionBuild.AtLeast:
                return TryComparison(">=", first, out pattern, out error);
            case SoftwarePolicyVersionBuild.AtMost:
                return TryComparison("<=", first, out pattern, out error);
            case SoftwarePolicyVersionBuild.Below:
                return TryComparison("<", first, out pattern, out error);
            case SoftwarePolicyVersionBuild.Range:
                if (!TryVersionToken(first, out var minimum, out error) ||
                    !TryVersionToken(second, out var maximum, out error))
                {
                    return false;
                }

                pattern = ">=" + minimum + ",<" + maximum;
                if (!SoftwarePolicyMatcher.TryValidateVersionPattern(pattern, out _))
                {
                    error = "버전 범위가 올바르지 않습니다.";
                    return false;
                }

                return Fits(pattern, MaxVersionPatternLength, out error);
            case SoftwarePolicyVersionBuild.Raw:
                if (string.IsNullOrWhiteSpace(first))
                {
                    error = string.Empty;
                    return true;
                }

                var raw = first.Trim();
                if (!SoftwarePolicyMatcher.TryValidateVersionPattern(raw, out _))
                {
                    error = "버전 패턴이 올바르지 않습니다. 예: 16.* 또는 >=17.0,<18.0";
                    return false;
                }

                pattern = raw;
                return Fits(pattern, MaxVersionPatternLength, out error);
            default:
                error = "버전 방식을 고르세요.";
                return false;
        }
    }

    private static bool TryComparison(string op, string? text, out string? pattern, out string error)
    {
        pattern = null;
        if (!TryVersionToken(text, out var version, out error))
        {
            return false;
        }

        pattern = op + version;
        return Fits(pattern, MaxVersionPatternLength, out error);
    }

    private static bool TryLiteral(string? text, out string literal, out string error)
    {
        literal = text?.Trim() ?? string.Empty;
        if (literal.Length == 0)
        {
            error = "값을 입력하세요.";
            return false;
        }

        if (literal.IndexOfAny(['*', '?']) >= 0 ||
            literal.StartsWith(SoftwarePolicyMatcher.RegexPrefix, StringComparison.Ordinal))
        {
            error = "* , ? , re: 는 와일드카드나 정규식에서 입력하세요.";
            return false;
        }

        if (literal.Length > MaxProductPatternLength)
        {
            error = "값이 256자를 넘습니다.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryVersionToken(string? text, out string token, out string error)
    {
        token = text?.Trim() ?? string.Empty;
        if (token.Length == 0 ||
            token[0] is '<' or '>' or '=' ||
            token.IndexOfAny([',', '*', '?', ' ', '\t']) >= 0 ||
            !token.Any(char.IsAsciiDigit))
        {
            error = "버전에 숫자가 있어야 하고, 쉼표나 와일드카드는 넣을 수 없습니다.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryGlob(string? text, out string pattern, out string error)
    {
        pattern = text?.Trim() ?? string.Empty;
        if (pattern.IndexOfAny(['*', '?']) < 0 ||
            pattern.StartsWith(SoftwarePolicyMatcher.RegexPrefix, StringComparison.Ordinal))
        {
            error = "* 또는 ? 가 있는 와일드카드를 입력하세요.";
            return false;
        }

        return Fits(pattern, MaxProductPatternLength, out error);
    }

    private static bool TryRegex(string? text, out string pattern, out string error)
    {
        pattern = text?.Trim() ?? string.Empty;
        if (pattern.Length == 0)
        {
            error = "정규식을 입력하세요.";
            return false;
        }

        if (!pattern.StartsWith(SoftwarePolicyMatcher.RegexPrefix, StringComparison.Ordinal))
        {
            pattern = SoftwarePolicyMatcher.RegexPrefix + pattern;
        }

        if (!SoftwarePolicyMatcher.TryValidatePattern(pattern, out _))
        {
            error = "정규식이 올바르지 않거나 지원하지 않는 문법입니다.";
            return false;
        }

        return Fits(pattern, MaxProductPatternLength, out error);
    }

    private static bool TryOneOf(string? text, out string pattern, out string error)
    {
        pattern = string.Empty;
        var lines = (text ?? string.Empty)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
        {
            error = "이름을 한 줄에 하나 입력하세요.";
            return false;
        }

        pattern = SoftwarePolicyMatcher.RegexPrefix + "^(?:" + string.Join('|', lines.Select(Regex.Escape)) + ")$";
        if (!SoftwarePolicyMatcher.TryValidatePattern(pattern, out _))
        {
            error = "이름 목록으로 정규식을 만들지 못했습니다.";
            return false;
        }

        return Fits(pattern, MaxProductPatternLength, out error);
    }

    private static bool Fits(string pattern, int maxLength, out string error)
    {
        if (pattern.Length > maxLength)
        {
            error = $"패턴이 {maxLength}자를 넘습니다.";
            return false;
        }

        error = string.Empty;
        return true;
    }
}
