import 'dart:math' as math;

import 'package:material_ui/material_ui.dart';

class _CoverPalette {
  const _CoverPalette(this.bgTop, this.bgBottom, this.accent);
  final Color bgTop;
  final Color bgBottom;
  final Color accent;
}

class ProceduralCoverSpec {
  const ProceduralCoverSpec({
    required this.bgTop,
    required this.bgBottom,
    required this.accent,
    required this.flipDirection,
    required this.rotationRadians,
    required this.cornerRadius,
    required this.monogram,
    required this.displayTitle,
    required this.noticeText,
    required this.seedKey,
  });

  final Color bgTop;
  final Color bgBottom;
  final Color accent;
  final bool flipDirection;
  final double rotationRadians;
  final double cornerRadius;
  final String monogram;
  final String displayTitle;
  final String noticeText;
  final String seedKey;
}

/// Deterministic FNV-1a fallback poster generator matching MyTorrent Desktop
/// (`PosterImageCache.cs` / `ProceduralPosterView.axaml`).
class ProceduralCoverGenerator {
  ProceduralCoverGenerator._();

  static const List<_CoverPalette> _palettes = [
    _CoverPalette(Color(0xFF1E1B4B), Color(0xFF090910), Color(0xFF818CF8)),
    _CoverPalette(Color(0xFF4C0519), Color(0xFF0B090C), Color(0xFFFB7185)),
    _CoverPalette(Color(0xFF064E3B), Color(0xFF070B0A), Color(0xFF34D399)),
    _CoverPalette(Color(0xFF172554), Color(0xFF070A12), Color(0xFF60A5FA)),
    _CoverPalette(Color(0xFF581C87), Color(0xFF0A0712), Color(0xFFC084FC)),
    _CoverPalette(Color(0xFF7C2D12), Color(0xFF0D0807), Color(0xFFFB923C)),
    _CoverPalette(Color(0xFF134E4A), Color(0xFF070C0C), Color(0xFF2DD4BF)),
    _CoverPalette(Color(0xFF701A75), Color(0xFF0C070E), Color(0xFFE879F9)),
    _CoverPalette(Color(0xFF1E293B), Color(0xFF080B10), Color(0xFF38BDF8)),
    _CoverPalette(Color(0xFF713F12), Color(0xFF0C0A07), Color(0xFFFACC15)),
  ];

  static ProceduralCoverSpec create({String? title, String? imdbId}) {
    final safeTitle =
        (title == null || title.trim().isEmpty) ? 'Untitled' : title.trim();
    final seedKey = (imdbId != null && imdbId.trim().isNotEmpty)
        ? '${imdbId.trim()}|$safeTitle'
        : safeTitle;
    final hash = _fnv1a(seedKey);
    final palette = _palettes[hash % _palettes.length];
    final flip = (hash & 1) == 1;
    final deg = (14 + ((hash >> 10) % 55)).toDouble();
    final rad = (flip ? deg : -deg) * math.pi / 180.0;
    final radius = (12 + ((hash >> 15) % 44)).toDouble();

    return ProceduralCoverSpec(
      bgTop: palette.bgTop,
      bgBottom: palette.bgBottom,
      accent: palette.accent,
      flipDirection: flip,
      rotationRadians: rad,
      cornerRadius: radius,
      monogram: extractMonogram(safeTitle),
      displayTitle: safeTitle,
      noticeText: 'Cover is not available',
      seedKey: seedKey,
    );
  }

  static String extractMonogram(String title) {
    final rawWords = title
        .split(RegExp(r'[\s:\-_./]+'))
        .where((w) => w.isNotEmpty)
        .toList();
    if (rawWords.isEmpty) return '?';
    const stopWords = {'the', 'of', 'a', 'an'};
    var words =
        rawWords.where((w) => !stopWords.contains(w.toLowerCase())).toList();
    if (words.isEmpty) words = rawWords;

    if (words.length == 1) {
      final clean = words.first.replaceAll(RegExp(r'[^A-Za-z0-9]'), '');
      if (clean.isEmpty) return '?';
      return clean
          .substring(0, clean.length < 2 ? clean.length : 2)
          .toUpperCase();
    }

    String firstChar(String s) {
      final m = RegExp(r'[A-Za-z0-9]').firstMatch(s);
      return m?.group(0)?.toUpperCase() ?? '';
    }

    final mono = '${firstChar(words[0])}${firstChar(words[1])}';
    return mono.isEmpty ? '?' : mono;
  }

  static int _fnv1a(String input) {
    var hash = 0x811c9dc5;
    for (final unit in input.toLowerCase().codeUnits) {
      hash ^= unit;
      hash = (hash * 0x01000193) & 0xFFFFFFFF;
    }
    return hash;
  }
}

class ProceduralPoster extends StatelessWidget {
  const ProceduralPoster({
    super.key,
    required this.title,
    this.imdbId,
    this.compact = false,
  });

  final String title;
  final String? imdbId;
  final bool compact;

  @override
  Widget build(BuildContext context) {
    final spec = ProceduralCoverGenerator.create(title: title, imdbId: imdbId);
    return DecoratedBox(
      decoration: BoxDecoration(
        gradient: LinearGradient(
          begin: spec.flipDirection ? Alignment.topRight : Alignment.topLeft,
          end: spec.flipDirection ? Alignment.bottomLeft : Alignment.bottomRight,
          colors: [spec.bgTop, spec.bgBottom],
        ),
      ),
      child: Stack(
        fit: StackFit.expand,
        children: [
          Positioned(
            top: -36,
            right: -32,
            child: Container(
              width: compact ? 110 : 170,
              height: compact ? 110 : 170,
              decoration: BoxDecoration(
                shape: BoxShape.circle,
                gradient: RadialGradient(
                  colors: [
                    spec.accent.withValues(alpha: 0.45),
                    spec.accent.withValues(alpha: 0),
                  ],
                ),
              ),
            ),
          ),
          Positioned(
            bottom: -30,
            left: -26,
            child: Container(
              width: compact ? 90 : 140,
              height: compact ? 90 : 140,
              decoration: BoxDecoration(
                shape: BoxShape.circle,
                gradient: RadialGradient(
                  colors: [
                    spec.bgTop.withValues(alpha: 0.5),
                    spec.bgTop.withValues(alpha: 0),
                  ],
                ),
              ),
            ),
          ),
          Center(
            child: Padding(
              padding: const EdgeInsets.only(bottom: 32),
              child: Transform.rotate(
                angle: spec.rotationRadians,
                child: Container(
                  width: compact ? 70 : 112,
                  height: compact ? 70 : 112,
                  decoration: BoxDecoration(
                    borderRadius: BorderRadius.circular(spec.cornerRadius),
                    border: Border.all(
                      color: spec.accent.withValues(alpha: 0.2),
                      width: 1.25,
                    ),
                  ),
                ),
              ),
            ),
          ),
          Center(
            child: Padding(
              padding: const EdgeInsets.only(bottom: 32),
              child: Text(
                spec.monogram,
                style: TextStyle(
                  fontSize: compact ? 38 : 60,
                  fontWeight: FontWeight.w900,
                  letterSpacing: -2,
                  color: Colors.white.withValues(alpha: 0.2),
                ),
              ),
            ),
          ),
          Positioned(
            left: compact ? 10 : 12,
            right: compact ? 10 : 12,
            bottom: compact ? 10 : 34,
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              mainAxisSize: MainAxisSize.min,
              children: [
                Container(
                  width: 24,
                  height: 3,
                  decoration: BoxDecoration(
                    color: spec.accent,
                    borderRadius: BorderRadius.circular(2),
                  ),
                ),
                const SizedBox(height: 6),
                Text(
                  spec.displayTitle,
                  maxLines: compact ? 2 : 3,
                  overflow: TextOverflow.ellipsis,
                  style: TextStyle(
                    fontSize: compact ? 11 : 14,
                    fontWeight: FontWeight.w700,
                    color: Colors.white,
                    height: 1.15,
                  ),
                ),
                const SizedBox(height: 3),
                Text(
                  spec.noticeText,
                  maxLines: 2,
                  overflow: TextOverflow.ellipsis,
                  style: TextStyle(
                    fontSize: compact ? 9 : 10.5,
                    color: Colors.white.withValues(alpha: 0.72),
                  ),
                ),
              ],
            ),
          ),
        ],
      ),
    );
  }
}

class NetworkOrProceduralPoster extends StatelessWidget {
  const NetworkOrProceduralPoster({
    super.key,
    required this.url,
    required this.title,
    this.imdbId,
    this.compact = false,
  });

  final String? url;
  final String title;
  final String? imdbId;
  final bool compact;

  @override
  Widget build(BuildContext context) {
    final cleanUrl = (url ?? '').trim();
    if (cleanUrl.isEmpty) {
      return ProceduralPoster(title: title, imdbId: imdbId, compact: compact);
    }
    return Image.network(
      cleanUrl,
      fit: BoxFit.cover,
      gaplessPlayback: true,
      errorBuilder: (_, _, _) =>
          ProceduralPoster(title: title, imdbId: imdbId, compact: compact),
      loadingBuilder: (context, child, progress) {
        if (progress == null) return child;
        return ProceduralPoster(title: title, imdbId: imdbId, compact: compact);
      },
    );
  }
}
