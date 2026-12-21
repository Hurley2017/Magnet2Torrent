import type { Metadata, Viewport } from 'next';
import './globals.css';

export const metadata: Metadata = {
  title: 'MyTorrent v4.3.0 — Dark Cinema BitTorrent Search, IMDb Library & GPU Streamer',
  description:
    'Search 11 public BitTorrent indexes concurrently and enjoy the revamped dark cinema desktop app featuring an IMDb-backed Library with hover-lift cards & title marquee, Continue Watching, Watchlist, highest-seeder Stream/Download picker, and a polished glass-capsule libmpv player on Windows, macOS, and Linux.',
  openGraph: {
    title: 'MyTorrent v4.3.0 — Dark Cinema BitTorrent Search, Library & GPU Streamer',
    description:
      'Open-source 11-source BitTorrent search portal & revamped dark cinema Windows/macOS/Linux desktop app with IMDb Library, procedural covers, seeder-first picker, and smooth libmpv streaming.',
    type: 'website',
  },
};

export const viewport: Viewport = {
  themeColor: '#070709',
  width: 'device-width',
  initialScale: 1,
};

export default function RootLayout({
  children,
}: Readonly<{
  children: React.ReactNode;
}>) {
  return (
    <html lang="en" className="dark">
      <body className="min-h-screen bg-[#070709] text-white antialiased selection:bg-red-600 selection:text-white">
        {children}
      </body>
    </html>
  );
}
