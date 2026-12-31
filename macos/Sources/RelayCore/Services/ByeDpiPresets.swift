import Foundation

public enum ByeDpiPresets {
    public static let customPresetName = "Custom"
    public static let defaultPresetName = "General (Disorder + TLS)"

    public static let builtIn: [ByeDpiPreset] = [
        ByeDpiPreset(
            name: "General (Disorder + TLS)",
            arguments: "--split 1 --disorder 3+s --mod-http=h,d --auto=torst --tlsrec 1+s"
        ),
        ByeDpiPreset(
            name: "Discord & YouTube (OOB)",
            arguments: "--oob 1 --split 1+s --disorder 1 --tlsrec 1+s --auto=torst"
        ),
        ByeDpiPreset(
            name: "Split + Fake TTL",
            arguments: "--fake -1 --ttl 8 --split 2 --disorder 3+s --tlsrec 1+s"
        ),
        ByeDpiPreset(
            name: "TLS Record Split",
            arguments: "--tlsrec 1+s --split 1 --mod-http=h,d"
        )
    ]

    public static func allPresets() -> [ByeDpiPreset] {
        builtIn + [ByeDpiPreset(name: customPresetName, arguments: "", isCustom: true)]
    }

    public static func resolveArguments(presetName: String, customArguments: String) -> String {
        if presetName.caseInsensitiveCompare(customPresetName) == .orderedSame {
            return customArguments.trimmingCharacters(in: .whitespacesAndNewlines)
        }
        if let found = builtIn.first(where: { $0.name.caseInsensitiveCompare(presetName) == .orderedSame }) {
            return found.arguments
        }
        return builtIn[0].arguments
    }

    /// Splits a CLI argument string supporting single and double quotes.
    public static func splitArguments(_ commandLine: String) -> [String] {
        var result: [String] = []
        var current = ""
        var quote: Character?
        var escaping = false

        for ch in commandLine {
            if escaping {
                current.append(ch)
                escaping = false
                continue
            }
            if ch == "\\" && quote != "'" {
                escaping = true
                continue
            }
            if let activeQuote = quote {
                if ch == activeQuote {
                    quote = nil
                } else {
                    current.append(ch)
                }
                continue
            }
            if ch == "\"" || ch == "'" {
                quote = ch
                continue
            }
            if ch.isWhitespace {
                if !current.isEmpty {
                    result.append(current)
                    current = ""
                }
            } else {
                current.append(ch)
            }
        }
        if !current.isEmpty {
            result.append(current)
        }
        return result
    }
}
