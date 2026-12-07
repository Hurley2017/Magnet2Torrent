import type { Metadata, Viewport } from 'next';
import './globals.css';

export const metadata: Metadata = {
  title: 'MyTorrent v4.0.0 — Search Torrents & Cross-Platform P2P Client',
  description:
    'Search across 11 public BitTorrent indexes with automatic movie and series dossiers, or download MyTorrent v4.0.0 for Windows, macOS, and Linux with zero-copy GPU libmpv streaming. Strictly for legal and open-source distribution.',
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
