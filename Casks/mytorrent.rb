cask "mytorrent" do
  arch arm: "osx-arm64", intel: "osx-x64"

  version "4.1.0"
  sha256 arm:   "e928b69fda42e1c5454307698fceb71a0aefe13dc80c6bd4539d5d4d6ff83cc8",
         intel: "26f2b1c83398d8afead83bf0850d405b63cb3b1e125d33573ad8cd0bea582894"

  url "https://github.com/Hurley2017/Magnet2Torrent/releases/download/v#{version}/MyTorrent-#{version}-#{arch}.dmg",
      verified: "github.com/Hurley2017/Magnet2Torrent/"
  name "MyTorrent"
  desc "Cross-platform BitTorrent search, GPU video streamer, and download client"
  homepage "https://magnet2torrent-iota.vercel.app/"

  livecheck do
    url :url
    strategy :github_latest
  end

  app "MyTorrent.app"

  zap trash: [
    "~/Library/Application Support/MyTorrent",
    "~/Library/Caches/MyTorrent",
    "~/Library/Preferences/com.mytorrent.desktop.plist",
  ]
end
