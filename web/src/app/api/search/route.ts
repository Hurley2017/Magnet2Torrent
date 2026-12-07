import { NextRequest, NextResponse } from 'next/server';
import { searchAllProviders, searchStremioProvidersByImdb } from '@/lib/providers';
import {
  partitionAndSortResults,
  prefetchMediaCandidates,
  resolveMatchedMedia,
} from '@/lib/media';

export const dynamic = 'force-dynamic';
export const maxDuration = 10;

export async function GET(request: NextRequest) {
  const query = (request.nextUrl.searchParams.get('q') || '').trim();

  if (!query) {
    return NextResponse.json(
      { error: 'Please enter a search query.' },
      { status: 400 }
    );
  }

  if (query.length > 200) {
    return NextResponse.json(
      { error: 'Search query is too long (max 200 characters).' },
      { status: 400 }
    );
  }

  const startedAt = Date.now();
  try {
    const [searchOut, candidates] = await Promise.all([
      searchAllProviders(query),
      prefetchMediaCandidates(query),
    ]);

    const stremioOuts = await searchStremioProvidersByImdb(
      candidates?.movie?.id,
      candidates?.series?.id
    );
    const stremioItems = stremioOuts.flatMap((o) => o.items);
    const stremioStats = stremioOuts.map((o) => o.stat);
    const mergedResults =
      stremioItems.length > 0
        ? [...searchOut.results, ...stremioItems].sort((a, b) => b.seeds - a.seeds)
        : searchOut.results;
    const mergedStats =
      stremioStats.length > 0
        ? [...searchOut.providerStats, ...stremioStats]
        : searchOut.providerStats;
    const totalRawHits = searchOut.totalRawHits + stremioItems.length;

    const media = await resolveMatchedMedia(candidates, mergedResults);
    const results = partitionAndSortResults(mergedResults, media);

    return NextResponse.json(
      {
        query,
        totalRawHits,
        results,
        providerStats: mergedStats,
        media,
        durationMs: Date.now() - startedAt,
      },
      {
        headers: {
          'Cache-Control': 'no-store',
        },
      }
    );
  } catch (err) {
    const message = err instanceof Error ? err.message : 'Search failed';
    return NextResponse.json(
      { error: message },
      { status: 500 }
    );
  }
}
