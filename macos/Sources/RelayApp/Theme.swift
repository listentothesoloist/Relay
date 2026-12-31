import SwiftUI

enum RelayTheme {
    static let canvas = Color(red: 0.09, green: 0.095, blue: 0.11)
    static let sidebar = Color(red: 0.11, green: 0.115, blue: 0.135)
    static let card = Color(red: 0.135, green: 0.14, blue: 0.165)
    static let cardElevated = Color(red: 0.165, green: 0.175, blue: 0.205)
    static let border = Color.white.opacity(0.08)
    static let platinum = Color(red: 0.914, green: 0.925, blue: 0.941)
    static let darkText = Color(red: 0.078, green: 0.086, blue: 0.102)
    static let textPrimary = Color(red: 0.94, green: 0.95, blue: 0.96)
    static let textSecondary = Color(red: 0.65, green: 0.68, blue: 0.72)
    static let textMuted = Color(red: 0.48, green: 0.51, blue: 0.56)

    static let ok = Color(red: 0.518, green: 0.710, blue: 0.588)
    static let warn = Color(red: 0.820, green: 0.694, blue: 0.455)
    static let err = Color(red: 0.851, green: 0.486, blue: 0.486)
    static let idle = Color(red: 0.40, green: 0.43, blue: 0.47)
}

struct RelayBentoCard<Content: View>: View {
    let padding: CGFloat
    @ViewBuilder let content: () -> Content

    init(padding: CGFloat = 14, @ViewBuilder content: @escaping () -> Content) {
        self.padding = padding
        self.content = content
    }

    var body: some View {
        content()
            .padding(padding)
            .background(
                RoundedRectangle(cornerRadius: 12, style: .continuous)
                    .fill(RelayTheme.card)
            )
            .overlay(
                RoundedRectangle(cornerRadius: 12, style: .continuous)
                    .stroke(RelayTheme.border, lineWidth: 1)
            )
    }
}

struct RelayPrimaryButtonStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.system(size: 13, weight: .semibold))
            .foregroundColor(RelayTheme.darkText)
            .padding(.horizontal, 14)
            .frame(height: 34)
            .background(
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .fill(RelayTheme.platinum.opacity(configuration.isPressed ? 0.82 : 1.0))
            )
    }
}

struct RelaySecondaryButtonStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.system(size: 13, weight: .medium))
            .foregroundColor(RelayTheme.textPrimary)
            .padding(.horizontal, 13)
            .frame(height: 34)
            .background(
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .fill(Color.white.opacity(configuration.isPressed ? 0.14 : 0.08))
            )
            .overlay(
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .stroke(Color.white.opacity(0.10), lineWidth: 1)
            )
    }
}

struct RelayDangerButtonStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.system(size: 13, weight: .semibold))
            .foregroundColor(RelayTheme.err)
            .padding(.horizontal, 13)
            .frame(height: 34)
            .background(
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .fill(RelayTheme.err.opacity(configuration.isPressed ? 0.22 : 0.12))
            )
            .overlay(
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .stroke(RelayTheme.err.opacity(0.32), lineWidth: 1)
            )
    }
}
