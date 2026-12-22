import 'package:material_ui/material_ui.dart';

import '../models/torrent_models.dart';
import '../theme/app_theme.dart';
import 'procedural_poster.dart';

/// True 2:3 dark cinema poster card matching MyTorrent Desktop v4.3.0:
/// - Type chip (top-left), Watchlist/Remove icon (top-right), Rating chip (bottom-left)
/// - Optional Continue Watching crimson progress bar + Resume play button + timestamp
class PosterCard extends StatelessWidget {
  const PosterCard({
    super.key,
    required this.title,
    required this.typeBadge,
    required this.metaLine,
    this.posterUrl,
    this.imdbId,
    this.ratingBadge,
    this.isInWatchlist = false,
    this.onTap,
    this.onTopRightAction,
    this.topRightIcon,
    this.progressFraction,
    this.timestampLine,
    this.onResume,
    this.width,
  });

  factory PosterCard.fromLibraryItem({
    Key? key,
    required LibraryItem item,
    required VoidCallback onTap,
    required VoidCallback onToggleWatchlist,
    double? width,
  }) =>
      PosterCard(
        key: key,
        title: item.name,
        typeBadge: item.typeBadge,
        metaLine: item.cardMetaLine,
        posterUrl: item.poster,
        imdbId: item.imdbId,
        ratingBadge: item.ratingBadge,
        isInWatchlist: item.isInWatchlist,
        onTap: onTap,
        onTopRightAction: onToggleWatchlist,
        topRightIcon: item.isInWatchlist ? Icons.bookmark : Icons.bookmark_add_outlined,
        width: width,
      );

  factory PosterCard.fromWatchHistory({
    Key? key,
    required WatchHistoryEntry entry,
    required VoidCallback onTap,
    required VoidCallback onResume,
    required VoidCallback onRemove,
    double? width,
  }) =>
      PosterCard(
        key: key,
        title: entry.title,
        typeBadge: entry.typeBadge,
        metaLine: entry.cardFooterMeta,
        posterUrl: entry.poster,
        imdbId: entry.imdbId,
        ratingBadge: entry.ratingBadge,
        onTap: onTap,
        onResume: onResume,
        onTopRightAction: onRemove,
        topRightIcon: Icons.close,
        progressFraction: entry.progressFraction,
        timestampLine: entry.timestampBadgeLine,
        width: width,
      );

  final String title;
  final String typeBadge;
  final String metaLine;
  final String? posterUrl;
  final String? imdbId;
  final String? ratingBadge;
  final bool isInWatchlist;
  final VoidCallback? onTap;
  final VoidCallback? onTopRightAction;
  final IconData? topRightIcon;
  final double? progressFraction;
  final String? timestampLine;
  final VoidCallback? onResume;
  final double? width;

  @override
  Widget build(BuildContext context) {
    final content = Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      mainAxisSize: MainAxisSize.min,
      children: [
        AspectRatio(
          aspectRatio: 2 / 3,
          child: Container(
            decoration: BoxDecoration(
              color: MyTorrentColors.surfaceElevated,
              borderRadius: BorderRadius.circular(MyTorrentRadii.md),
              border: Border.all(color: MyTorrentColors.glassBorder),
              boxShadow: const [
                BoxShadow(
                  color: Color(0x66000000),
                  blurRadius: 16,
                  offset: Offset(0, 6),
                ),
              ],
            ),
            child: ClipRRect(
              borderRadius: BorderRadius.circular(MyTorrentRadii.md - 1),
              child: Material(
                color: Colors.transparent,
                child: InkWell(
                  onTap: onTap,
                  child: Stack(
                    fit: StackFit.expand,
                    children: [
                      NetworkOrProceduralPoster(
                        url: posterUrl,
                        title: title,
                        imdbId: imdbId,
                      ),
                      const DecoratedBox(
                        decoration: BoxDecoration(
                          gradient: LinearGradient(
                            begin: Alignment.topCenter,
                            end: Alignment.bottomCenter,
                            stops: [0.0, 0.22, 0.62, 1.0],
                            colors: [
                              Color(0x88000000),
                              Color(0x00000000),
                              Color(0x00000000),
                              Color(0xCC000000),
                            ],
                          ),
                        ),
                      ),
                      Positioned(
                        top: 7,
                        left: 7,
                        child: Container(
                          padding: const EdgeInsets.symmetric(
                            horizontal: 6,
                            vertical: 2,
                          ),
                          decoration: BoxDecoration(
                            color: MyTorrentColors.mediaGlass,
                            borderRadius: BorderRadius.circular(4),
                            border: Border.all(
                              color: MyTorrentColors.mediaGlassBorder,
                            ),
                          ),
                          child: Text(
                            typeBadge,
                            style: const TextStyle(
                              fontSize: 9.5,
                              fontWeight: FontWeight.w800,
                              letterSpacing: 0.4,
                              color: Colors.white,
                            ),
                          ),
                        ),
                      ),
                      if (onTopRightAction != null && topRightIcon != null)
                        Positioned(
                          top: 6,
                          right: 6,
                          child: Material(
                            color: isInWatchlist
                                ? MyTorrentColors.accent
                                : MyTorrentColors.mediaGlass,
                            borderRadius: BorderRadius.circular(99),
                            child: InkWell(
                              onTap: onTopRightAction,
                              customBorder: const CircleBorder(),
                              child: Container(
                                width: 30,
                                height: 30,
                                decoration: BoxDecoration(
                                  shape: BoxShape.circle,
                                  border: Border.all(
                                    color: MyTorrentColors.mediaGlassBorder,
                                  ),
                                ),
                                child: Icon(
                                  topRightIcon,
                                  size: 15,
                                  color: Colors.white,
                                ),
                              ),
                            ),
                          ),
                        ),
                      if (ratingBadge != null)
                        Positioned(
                          left: 7,
                          bottom: progressFraction != null ? 13 : 7,
                          child: Container(
                            padding: const EdgeInsets.symmetric(
                              horizontal: 6,
                              vertical: 2,
                            ),
                            decoration: BoxDecoration(
                              color: MyTorrentColors.ratingSoft,
                              borderRadius: BorderRadius.circular(4),
                              border: Border.all(
                                color: MyTorrentColors.ratingBorder,
                              ),
                            ),
                            child: Text(
                              ratingBadge!,
                              style: const TextStyle(
                                fontSize: 10,
                                fontWeight: FontWeight.w800,
                                color: MyTorrentColors.ratingText,
                              ),
                            ),
                          ),
                        ),
                      if (onResume != null)
                        Positioned(
                          right: 7,
                          bottom: 13,
                          child: Material(
                            color: MyTorrentColors.accent,
                            shape: const CircleBorder(),
                            child: InkWell(
                              onTap: onResume,
                              customBorder: const CircleBorder(),
                              child: const SizedBox(
                                width: 32,
                                height: 32,
                                child: Icon(
                                  Icons.play_arrow_rounded,
                                  size: 19,
                                  color: Colors.white,
                                ),
                              ),
                            ),
                          ),
                        ),
                      if (progressFraction != null)
                        Positioned(
                          left: 0,
                          right: 0,
                          bottom: 0,
                          child: LinearProgressIndicator(
                            value: progressFraction!.clamp(0.0, 1.0),
                            minHeight: 4,
                            backgroundColor: const Color(0x80000000),
                            valueColor: const AlwaysStoppedAnimation(
                              MyTorrentColors.accent,
                            ),
                          ),
                        ),
                    ],
                  ),
                ),
              ),
            ),
          ),
        ),
        const SizedBox(height: 7),
        Padding(
          padding: const EdgeInsets.symmetric(horizontal: 2),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                title,
                maxLines: 1,
                overflow: TextOverflow.ellipsis,
                style: const TextStyle(
                  fontSize: 12.5,
                  fontWeight: FontWeight.w600,
                  color: MyTorrentColors.textPrimary,
                ),
              ),
              if (metaLine.isNotEmpty)
                Text(
                  metaLine,
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                  style: const TextStyle(
                    fontSize: 11,
                    color: MyTorrentColors.textMuted,
                  ),
                ),
              if (timestampLine != null)
                Text(
                  timestampLine!,
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                  style: const TextStyle(
                    fontSize: 10.5,
                    fontWeight: FontWeight.w700,
                    color: MyTorrentColors.accentText,
                  ),
                ),
            ],
          ),
        ),
      ],
    );

    if (width != null) {
      return SizedBox(width: width, child: content);
    }
    return content;
  }
}
