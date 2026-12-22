import 'package:material_ui/material_ui.dart';

/// Design tokens mirrored from MyTorrent Desktop v4.3.0 (`AppTheme.axaml`).
/// Single cohesive dark-only cinema theme.
class MyTorrentColors {
  MyTorrentColors._();

  static const Color appBg = Color(0xFF0A0A0C);
  static const Color sidebarBg = Color(0xFF111114);
  static const Color surface = Color(0xFF141418);
  static const Color surfaceElevated = Color(0xFF1B1B21);
  static const Color surfaceHover = Color(0xFF25252E);
  static const Color surfaceOverlay = Color(0xFF111116);

  static const Color borderSubtle = Color(0xFF26262F);
  static const Color borderStrong = Color(0xFF3B3B48);
  static const Color glassBorder = Color(0x26FFFFFF);
  static const Color mediaGlass = Color(0x99101014);
  static const Color mediaGlassBorder = Color(0x33FFFFFF);
  static const Color scrim = Color(0xB8000000);

  static const Color textPrimary = Color(0xFFFAFAFA);
  static const Color textBody = Color(0xFFD4D4D8);
  static const Color textSecondary = Color(0xFFA1A1AA);
  static const Color textMuted = Color(0xFF71717A);

  static const Color accent = Color(0xFFE11D48);
  static const Color accentHover = Color(0xFFF43F5E);
  static const Color accentPressed = Color(0xFFBE123C);
  static const Color accentSoft = Color(0xFF2C0E18);
  static const Color accentText = Color(0xFFFDA4AF);

  static const Color infoSoft = Color(0xFF0F1E3D);
  static const Color infoBorder = Color(0xFF1D4ED8);
  static const Color infoText = Color(0xFF93C5FD);

  static const Color successSoft = Color(0xFF052E16);
  static const Color successBorder = Color(0xFF15803D);
  static const Color successText = Color(0xFF4ADE80);

  static const Color warningSoft = Color(0xFF2B1803);
  static const Color warningBorder = Color(0xFF92400E);
  static const Color warningText = Color(0xFFFCD34D);

  static const Color dangerSoft = Color(0xFF2B0B12);
  static const Color dangerBorder = Color(0xFF991B1B);
  static const Color dangerText = Color(0xFFFCA5A5);

  static const Color ratingSoft = Color(0xE6231B05);
  static const Color ratingBorder = Color(0x80CA8A04);
  static const Color ratingText = Color(0xFFFDE047);

  static const Color progressTrack = Color(0xFF2A2A33);
}

class MyTorrentRadii {
  MyTorrentRadii._();

  static const double sm = 6;
  static const double md = 10;
  static const double lg = 16;
  static const double pill = 999;
}

class MyTorrentTheme {
  MyTorrentTheme._();

  static ThemeData get dark {
    const colorScheme = ColorScheme.dark(
      primary: MyTorrentColors.accent,
      onPrimary: Colors.white,
      secondary: MyTorrentColors.accentHover,
      onSecondary: Colors.white,
      surface: MyTorrentColors.surface,
      onSurface: MyTorrentColors.textPrimary,
      error: MyTorrentColors.dangerText,
      onError: Colors.black,
    );

    return ThemeData(
      useMaterial3: true,
      brightness: Brightness.dark,
      colorScheme: colorScheme,
      scaffoldBackgroundColor: MyTorrentColors.appBg,
      canvasColor: MyTorrentColors.sidebarBg,
      dividerColor: MyTorrentColors.borderSubtle,
      splashColor: MyTorrentColors.accent.withValues(alpha: 0.14),
      highlightColor: MyTorrentColors.surfaceHover.withValues(alpha: 0.4),
      appBarTheme: const AppBarTheme(
        backgroundColor: MyTorrentColors.appBg,
        foregroundColor: MyTorrentColors.textPrimary,
        elevation: 0,
        scrolledUnderElevation: 0,
        centerTitle: false,
        titleTextStyle: TextStyle(
          fontSize: 22,
          fontWeight: FontWeight.w800,
          letterSpacing: -0.4,
          color: MyTorrentColors.textPrimary,
        ),
      ),
      navigationBarTheme: NavigationBarThemeData(
        backgroundColor: MyTorrentColors.sidebarBg,
        indicatorColor: MyTorrentColors.accentSoft,
        surfaceTintColor: Colors.transparent,
        elevation: 0,
        height: 68,
        labelTextStyle: WidgetStateProperty.resolveWith((states) {
          final selected = states.contains(WidgetState.selected);
          return TextStyle(
            fontSize: 11,
            fontWeight: selected ? FontWeight.w700 : FontWeight.w500,
            color: selected
                ? MyTorrentColors.accentText
                : MyTorrentColors.textMuted,
          );
        }),
        iconTheme: WidgetStateProperty.resolveWith((states) {
          final selected = states.contains(WidgetState.selected);
          return IconThemeData(
            size: 22,
            color: selected
                ? MyTorrentColors.accentHover
                : MyTorrentColors.textMuted,
          );
        }),
      ),
      cardTheme: CardThemeData(
        color: MyTorrentColors.surface,
        elevation: 0,
        margin: EdgeInsets.zero,
        shape: RoundedRectangleBorder(
          borderRadius: BorderRadius.circular(MyTorrentRadii.md),
          side: const BorderSide(color: MyTorrentColors.borderSubtle),
        ),
      ),
      dialogTheme: DialogThemeData(
        backgroundColor: MyTorrentColors.surfaceOverlay,
        shape: RoundedRectangleBorder(
          borderRadius: BorderRadius.circular(MyTorrentRadii.lg),
          side: const BorderSide(color: MyTorrentColors.glassBorder),
        ),
      ),
      bottomSheetTheme: const BottomSheetThemeData(
        backgroundColor: MyTorrentColors.surfaceOverlay,
        modalBackgroundColor: MyTorrentColors.surfaceOverlay,
        surfaceTintColor: Colors.transparent,
        showDragHandle: true,
        shape: RoundedRectangleBorder(
          borderRadius: BorderRadius.vertical(
            top: Radius.circular(MyTorrentRadii.lg),
          ),
        ),
      ),
      snackBarTheme: SnackBarThemeData(
        backgroundColor: MyTorrentColors.surfaceOverlay,
        contentTextStyle: const TextStyle(
          color: MyTorrentColors.textPrimary,
          fontSize: 13,
        ),
        behavior: SnackBarBehavior.floating,
        shape: RoundedRectangleBorder(
          borderRadius: BorderRadius.circular(MyTorrentRadii.md),
          side: const BorderSide(color: MyTorrentColors.glassBorder),
        ),
      ),
      inputDecorationTheme: InputDecorationTheme(
        filled: true,
        fillColor: MyTorrentColors.surfaceElevated,
        hintStyle: const TextStyle(
          color: MyTorrentColors.textMuted,
          fontSize: 14,
        ),
        contentPadding: const EdgeInsets.symmetric(horizontal: 14, vertical: 12),
        border: OutlineInputBorder(
          borderRadius: BorderRadius.circular(MyTorrentRadii.md),
          borderSide: const BorderSide(color: MyTorrentColors.borderSubtle),
        ),
        enabledBorder: OutlineInputBorder(
          borderRadius: BorderRadius.circular(MyTorrentRadii.md),
          borderSide: const BorderSide(color: MyTorrentColors.borderSubtle),
        ),
        focusedBorder: OutlineInputBorder(
          borderRadius: BorderRadius.circular(MyTorrentRadii.md),
          borderSide: const BorderSide(color: MyTorrentColors.accent, width: 1.4),
        ),
      ),
      filledButtonTheme: FilledButtonThemeData(
        style: FilledButton.styleFrom(
          backgroundColor: MyTorrentColors.accent,
          foregroundColor: Colors.white,
          shape: RoundedRectangleBorder(
            borderRadius: BorderRadius.circular(MyTorrentRadii.sm),
          ),
          textStyle: const TextStyle(fontSize: 13, fontWeight: FontWeight.w700),
          padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 12),
        ),
      ),
      outlinedButtonTheme: OutlinedButtonThemeData(
        style: OutlinedButton.styleFrom(
          foregroundColor: MyTorrentColors.textPrimary,
          side: const BorderSide(color: MyTorrentColors.borderStrong),
          shape: RoundedRectangleBorder(
            borderRadius: BorderRadius.circular(MyTorrentRadii.sm),
          ),
          textStyle: const TextStyle(fontSize: 13, fontWeight: FontWeight.w600),
          padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 12),
        ),
      ),
      progressIndicatorTheme: const ProgressIndicatorThemeData(
        color: MyTorrentColors.accent,
        linearTrackColor: MyTorrentColors.progressTrack,
        linearMinHeight: 4,
      ),
      tooltipTheme: TooltipThemeData(
        decoration: BoxDecoration(
          color: MyTorrentColors.surfaceElevated,
          borderRadius: BorderRadius.circular(MyTorrentRadii.sm),
          border: Border.all(color: MyTorrentColors.borderStrong),
        ),
        textStyle: const TextStyle(
          color: MyTorrentColors.textPrimary,
          fontSize: 12,
        ),
      ),
      textTheme: const TextTheme(
        headlineMedium: TextStyle(
          fontSize: 26,
          fontWeight: FontWeight.w800,
          letterSpacing: -0.5,
          color: MyTorrentColors.textPrimary,
        ),
        titleLarge: TextStyle(
          fontSize: 20,
          fontWeight: FontWeight.w700,
          letterSpacing: -0.3,
          color: MyTorrentColors.textPrimary,
        ),
        titleMedium: TextStyle(
          fontSize: 15,
          fontWeight: FontWeight.w700,
          color: MyTorrentColors.textPrimary,
        ),
        bodyMedium: TextStyle(
          fontSize: 13,
          height: 1.4,
          color: MyTorrentColors.textBody,
        ),
        bodySmall: TextStyle(
          fontSize: 12,
          color: MyTorrentColors.textSecondary,
        ),
        labelSmall: TextStyle(
          fontSize: 11,
          color: MyTorrentColors.textMuted,
        ),
      ),
    );
  }
}
