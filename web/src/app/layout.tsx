import type { Metadata, Viewport } from 'next';
import './globals.css';

export const metadata: Metadata = {
  title: 'MyTorrent v4.2.0 — Cross-Platform BitTorrent Search, IMDb Library & GPU Streamer',
  description:
    'Search 11 public BitTorrent indexes concurrently, browse an IMDb-backed Library with Featured Spotlight, Continue Watching, Watchlist & procedural fallback covers, pick highest-seeder streams or downloads, and enjoy smooth GPU libmpv playback on Windows, macOS, and Linux.',
  openGraph: {
    title: 'MyTorrent v4.2.0 — Cross-Platform BitTorrent Search, Library & GPU Streamer',
    description:
      'Open-source 11-source BitTorrent search portal & native Windows/macOS/Linux desktop app with IMDb Library, Continue Watching, highest-seeder Stream/Download picker, and smooth libmpv streaming.',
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
