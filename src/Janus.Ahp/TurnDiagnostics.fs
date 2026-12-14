module Janus.Ahp.TurnDiagnostics

open System.Text.RegularExpressions

let redact (text: string) =
    let scrub pattern (replacement: string) input =
        Regex.Replace(input, pattern, replacement, RegexOptions.IgnoreCase, System.TimeSpan.FromMilliseconds 100.)
    try
        text.Substring(0, min text.Length 4096)
        |> scrub @"(?:https?|wss?)://\S+" "[链接已隐藏]"
        |> scrub @"(?:authorization|api[_-]?key|password|token|secret|bearer|cookie)\b.*" "[凭据已隐藏]"
        |> scrub @"(?:[A-Z]:[\\/]|/(?:home|Users|tmp)/)[^\r\n]*" "[路径已隐藏]"
        |> scrub @"\b(?:sk-|ghp_)[\w-]+" "[凭据已隐藏]"
    with :? RegexMatchTimeoutException -> "技术详情已隐藏"
