import 'package:material_ui/material_ui.dart';

import '../models/torrent_models.dart';
import '../theme/app_theme.dart';
import 'procedural_poster.dart';

class SpotlightBanner extends StatelessWidget {
  const SpotlightBanner({
    super.key,
    required this.item,
    required this.onOpenDetails,
    required this.onToggleWatchlist,
  });

  final LibraryItem item;
  final VoidCallback onOpenDetails;
  final VoidCallback onToggleWatchlist;

  @override
  Widget build(BuildContext context) {
    return Container(
      height: 224,
      decoration: BoxDecoration(
        color: MyTorrentColors.surfaceElevated,
        borderRadius: BorderRadius.circular(MyTorrentRadii.lg),
        border: Border.all(color: MyTorrentColors.glassBorder),
        boxShadow: const [
          BoxShadow(
            color: Color(0x99000000),
            blurRadius: 24,
            offset: Offset(0, 10),
          ),
        ],
      ),
      child: ClipRRect(
        borderRadius: BorderRadius.circular(MyTorrentRadii.lg - 1),
        child: Stack(
          fit: StackFit.expand,
          children: [
            NetworkOrProceduralPoster(
              url: item.background ?? item.poster,
              title: item.name,
              imdbId: item.imdbId,
            ),
            const DecoratedBox(
              decoration: BoxDecoration(
                gradient: LinearGradient(
                  begin: Alignment.centerLeft,
                  end: Alignment.centerRight,
                  stops: [0.0, 0.55, 1.0],
                  colors: [
                    Color(0xF50A0A0C),
                    Color(0xCC0A0A0C),
                    Color(0x550A0A0C),
                  ],
                ),
              ),
            ),
            const DecoratedBox(
              decoration: BoxDecoration(
                gradient: LinearGradient(
                  begin: Alignment.topCenter,
                  end: Alignment.bottomCenter,
                  stops: [0.0, 0.55, 1.0],
                  colors: [
                    Color(0x000A0A0C),
                    Color(0x000A0A0C),
                    Color(0xB30A0A0C),
                  ],
                ),
              ),
            ),
            Padding(
              padding: const EdgeInsets.all(16),
              child: Row(
                children: [
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      mainAxisAlignment: MainAxisAlignment.end,
                      children: [
                        Row(
                          children: [
                            Container(
                              padding: const EdgeInsets.symmetric(
                                horizontal: 7,
                                vertical: 3,
                              ),
                              decoration: BoxDecoration(
                                color: MyTorrentColors.accentSoft,
                                borderRadius: BorderRadius.circular(4),
                                border: Border.all(
                                  color: MyTorrentColors.accent
                                      .withValues(alpha: 0.55),
                                ),
                              ),
                              child: Text(
                                'SPOTLIGHT • ${item.typeBadge}',
                                style: const TextStyle(
                                  fontSize: 9.5,
                                  fontWeight: FontWeight.w800,
                                  letterSpacing: 0.6,
                                  color: MyTorrentColors.accentText,
                                ),
                              ),
                            ),
                            if (item.ratingBadge != null) ...[
                              const SizedBox(width: 6),
                              Container(
                                padding: const EdgeInsets.symmetric(
                                  horizontal: 6,
                                  vertical: 3,
                                ),
                                decoration: BoxDecoration(
                                  color: MyTorrentColors.ratingSoft,
                                  borderRadius: BorderRadius.circular(4),
                                  border: Border.all(
                                    color: MyTorrentColors.ratingBorder,
                                  ),
                                ),
                                child: Text(
                                  item.ratingBadge!,
                                  style: const TextStyle(
                                    fontSize: 10,
                                    fontWeight: FontWeight.w800,
                                    color: MyTorrentColors.ratingText,
                                  ),
                                ),
                              ),
                            ],
                          ],
                        ),
                        const SizedBox(height: 8),
                        Text(
                          item.name,
                          maxLines: 2,
                          overflow: TextOverflow.ellipsis,
                          style: const TextStyle(
                            fontSize: 20,
                            fontWeight: FontWeight.w800,
                            letterSpacing: -0.4,
                            height: 1.15,
                            color: MyTorrentColors.textPrimary,
                          ),
                        ),
                        const SizedBox(height: 4),
                        Text(
                          [
                            if (item.year != null && item.year!.isNotEmpty)
                              item.year!,
                            if (item.runtime != null &&
                                item.runtime!.isNotEmpty)
                              item.runtime!,
                            if (item.genres.isNotEmpty)
                              item.genres.take(2).join(' / '),
                          ].join(' • '),
                          maxLines: 1,
                          overflow: TextOverflow.ellipsis,
                          style: const TextStyle(
                            fontSize: 11.5,
                            color: MyTorrentColors.textSecondary,
                          ),
                        ),
                        if ((item.description ?? '').isNotEmpty) ...[
                          const SizedBox(height: 6),
                          Text(
                            item.description!,
                            maxLines: 2,
                            overflow: TextOverflow.ellipsis,
                            style: const TextStyle(
                              fontSize: 12,
                              height: 1.35,
                              color: MyTorrentColors.textBody,
                            ),
                          ),
                        ],
                        const SizedBox(height: 12),
                        Row(
                          children: [
                            FilledButton.icon(
                              onPressed: onOpenDetails,
                              icon: const Icon(
                                Icons.play_arrow_rounded,
                                size: 18,
                              ),
                              label: const Text('Stream / Get'),
                              style: FilledButton.styleFrom(
                                padding: const EdgeInsets.symmetric(
                                  horizontal: 14,
                                  vertical: 8,
                                ),
                                minimumSize: const Size(0, 36),
                              ),
                            ),
                            const SizedBox(width: 8),
                            IconButton.outlined(
                              onPressed: onToggleWatchlist,
                              tooltip: item.isInWatchlist
                                  ? 'Remove from Watchlist'
                                  : 'Add to Watchlist',
                              style: IconButton.styleFrom(
                                backgroundColor: item.isInWatchlist
                                    ? MyTorrentColors.accentSoft
                                    : MyTorrentColors.mediaGlass,
                                side: BorderSide(
                                  color: item.isInWatchlist
                                      ? MyTorrentColors.accent
                                      : MyTorrentColors.mediaGlassBorder,
                                ),
                                minimumSize: const Size(36, 36),
                              ),
                              icon: Icon(
                                item.isInWatchlist
                                    ? Icons.bookmark
                                    : Icons.bookmark_add_outlined,
                                size: 18,
                                color: item.isInWatchlist
                                    ? MyTorrentColors.accentHover
                                    : Colors.white,
                              ),
                            ),
                          ],
                        ),
                      ],
                    ),
                  ),
                  const SizedBox(width: 12),
                  SizedBox(
                    width: 102,
                    child: AspectRatio(
                      aspectRatio: 2 / 3,
                      child: Container(
                        decoration: BoxDecoration(
                          borderRadius:
                              BorderRadius.circular(MyTorrentRadii.md),
                          border: Border.all(
                            color: MyTorrentColors.mediaGlassBorder,
                          ),
                        ),
                        child: ClipRRect(
                          borderRadius:
                              BorderRadius.circular(MyTorrentRadii.md - 1),
                          child: NetworkOrProceduralPoster(
                            url: item.poster,
                            title: item.name,
                            imdbId: item.imdbId,
                            compact: true,
                          ),
                        ),
                      ),
                    ),
                  ),
                ],
              ),
            ),
          ],
        ),
      ),
    );
  }
}
