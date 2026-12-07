import type { Metadata, Viewport } from 'next';
import './globals.css';

export const metadata: Metadata = {
  title: 'MyTorrent v4.1.0 — Cross-Platform BitTorrent Search, GPU Streamer & P2P Client',
  description:
    'Search 11 public BitTorrent indexes concurrently with automatic movie & series dossiers, SSRF-hardened magnet resolution, and zero-copy GPU libmpv streaming. Available for Windows (PowerShell / Scoop / .exe), macOS (Homebrew / curl / .dmg), and Linux (Snap / curl / .deb / AppImage).',
  openGraph: {
    title: 'MyTorrent — Cross-Platform BitTorrent Search & GPU Media Streamer',
    description:
      'Open-source 11-source BitTorrent search portal & native Windows/macOS/Linux desktop app powered by .NET 10, Avalonia 12, MonoTorrent, and libmpv.',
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
