#!/usr/bin/env bash
set -euo pipefail

# Build a standalone self-contained linux-x64 release tarball for BetterJoy2.
# Both CLI/daemon (betterjoy) and Avalonia GUI (betterjoy-gui) share one .NET 10
# runtime inside lib/, so no .NET SDK or runtime needs to be installed by users.
VERSION="${1:-v9.0.0-rc.2}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
OUT_ROOT="$REPO_ROOT/dist-linux"
if [[ "$VERSION" == *-linux* ]]; then
  PKG_NAME="BetterJoy2-${VERSION}-x64"
else
  PKG_NAME="BetterJoy2-${VERSION}-linux-x64"
fi
BUNDLE_DIR="$OUT_ROOT/$PKG_NAME"
LIB_DIR="$BUNDLE_DIR/lib"

rm -rf "$BUNDLE_DIR" "$OUT_ROOT/${PKG_NAME}.tar.gz" "$OUT_ROOT/${PKG_NAME}.tar.gz.sha256"
mkdir -p "$LIB_DIR" "$BUNDLE_DIR/udev" "$BUNDLE_DIR/systemd" "$BUNDLE_DIR/icons"

echo "==> Publishing BetterJoy2 CLI/daemon (linux-x64 self-contained)..."
dotnet publish "$REPO_ROOT/BetterJoy.Linux/BetterJoy.Linux.csproj" \
  -c Release -r linux-x64 --self-contained true \
  -p:DebugType=None -p:DebugSymbols=false \
  -o "$LIB_DIR"

echo "==> Publishing BetterJoy2 GUI (GTK4/Libadwaita, KDE Breeze, Avalonia fallback) (linux-x64 self-contained)..."
dotnet publish "$REPO_ROOT/BetterJoy.App/BetterJoy.App.csproj" \
  -c Release -r linux-x64 --self-contained true \
  -p:DebugType=None -p:DebugSymbols=false \
  -o "$LIB_DIR"

chmod +x "$LIB_DIR/betterjoy" "$LIB_DIR/betterjoy-gui"

# Thin portable entry wrappers (work both in-place from extracted tarball and installed)
cat > "$BUNDLE_DIR/betterjoy" <<'EOF'
#!/usr/bin/env bash
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
exec "$SCRIPT_DIR/lib/betterjoy" "$@"
EOF
chmod +x "$BUNDLE_DIR/betterjoy"

cat > "$BUNDLE_DIR/betterjoy-gui" <<'EOF'
#!/usr/bin/env bash
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
exec "$SCRIPT_DIR/lib/betterjoy-gui" "$@"
EOF
chmod +x "$BUNDLE_DIR/betterjoy-gui"

cp "$SCRIPT_DIR/udev/70-betterjoy.rules" "$BUNDLE_DIR/udev/70-betterjoy.rules"
cp "$SCRIPT_DIR/udev/99-betterjoy-uinput.rules" "$BUNDLE_DIR/udev/99-betterjoy-uinput.rules"
cp "$SCRIPT_DIR/systemd/betterjoy.service" "$BUNDLE_DIR/systemd/betterjoy.service"
cp "$SCRIPT_DIR/betterjoy.desktop" "$BUNDLE_DIR/betterjoy.desktop"
cp "$SCRIPT_DIR/icons/betterjoy.svg" "$BUNDLE_DIR/icons/betterjoy.svg"
cp "$SCRIPT_DIR/icons/betterjoy.png" "$BUNDLE_DIR/icons/betterjoy.png"
cp "$SCRIPT_DIR/icons/betterjoy-symbolic.svg" "$BUNDLE_DIR/icons/betterjoy-symbolic.svg"
if [[ -d "$SCRIPT_DIR/gnome-extension/betterjoy@undecimer.github.io" ]]; then
  mkdir -p "$BUNDLE_DIR/gnome-extension"
  cp -a "$SCRIPT_DIR/gnome-extension/betterjoy@undecimer.github.io" "$BUNDLE_DIR/gnome-extension/"
fi
if [[ -d "$SCRIPT_DIR/kde-plasmoid/org.betterjoy.plasma" ]]; then
  mkdir -p "$BUNDLE_DIR/kde-plasmoid"
  cp -a "$SCRIPT_DIR/kde-plasmoid/org.betterjoy.plasma" "$BUNDLE_DIR/kde-plasmoid/"
fi
cp "$REPO_ROOT/LICENSE" "$BUNDLE_DIR/LICENSE"
cp "$REPO_ROOT/NOTICE" "$BUNDLE_DIR/NOTICE"
cp "$REPO_ROOT/README.md" "$BUNDLE_DIR/README.md"

cat > "$BUNDLE_DIR/install.sh" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail

# Standalone installer for prebuilt BetterJoy2 Linux x64 release (no .NET SDK required).
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
INSTALL_DIR="$HOME/.local/lib/betterjoy"
BIN_DIR="$HOME/.local/bin"
APPS_DIR="$HOME/.local/share/applications"
ICON_PNG_DIR="$HOME/.local/share/icons/hicolor/256x256/apps"
ICON_SVG_APPS_DIR="$HOME/.local/share/icons/hicolor/scalable/apps"
ICON_SVG_STATUS_DIR="$HOME/.local/share/icons/hicolor/scalable/status"
SYSTEMD_DIR="$HOME/.config/systemd/user"
INSTALL_UDEV=1

for arg in "$@"; do
  case "$arg" in
    --no-udev) INSTALL_UDEV=0 ;;
    *) echo "Unknown option: $arg" >&2; exit 1 ;;
  esac
done

echo "==> Installing BetterJoy2 binaries to $INSTALL_DIR..."
rm -rf "$INSTALL_DIR"
mkdir -p "$INSTALL_DIR" "$BIN_DIR" "$APPS_DIR" "$ICON_PNG_DIR" "$ICON_SVG_APPS_DIR" "$ICON_SVG_STATUS_DIR" "$SYSTEMD_DIR"
cp -a "$SCRIPT_DIR/lib/." "$INSTALL_DIR/"
ln -sf "$INSTALL_DIR/betterjoy" "$BIN_DIR/betterjoy"
ln -sf "$INSTALL_DIR/betterjoy-gui" "$BIN_DIR/betterjoy-gui"

echo "==> Installing desktop entry, icons, and user systemd unit..."
sed "s|__HOME__|$HOME|g" "$SCRIPT_DIR/betterjoy.desktop" > "$APPS_DIR/betterjoy.desktop"
cp "$SCRIPT_DIR/icons/betterjoy.png" "$ICON_PNG_DIR/betterjoy.png"
cp "$SCRIPT_DIR/icons/betterjoy.svg" "$ICON_SVG_APPS_DIR/betterjoy.svg"
cp "$SCRIPT_DIR/icons/betterjoy-symbolic.svg" "$ICON_SVG_STATUS_DIR/betterjoy-symbolic.svg"
cp "$SCRIPT_DIR/icons/betterjoy-symbolic.svg" "$ICON_SVG_APPS_DIR/betterjoy-symbolic.svg"
cp "$SCRIPT_DIR/systemd/betterjoy.service" "$SYSTEMD_DIR/betterjoy.service"

if command -v update-desktop-database >/dev/null 2>&1; then
  update-desktop-database "$APPS_DIR" >/dev/null 2>&1 || true
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then
  gtk-update-icon-cache -f -t "$HOME/.local/share/icons/hicolor" >/dev/null 2>&1 || true
fi
if command -v systemctl >/dev/null 2>&1; then
  systemctl --user daemon-reload >/dev/null 2>&1 || true
fi

GNOME_EXT_UUID="betterjoy@undecimer.github.io"
if [[ -d "$SCRIPT_DIR/gnome-extension/$GNOME_EXT_UUID" ]]; then
  GNOME_EXT_DST="$HOME/.local/share/gnome-shell/extensions/$GNOME_EXT_UUID"
  echo "==> Installing GNOME Shell Quick Settings extension ($GNOME_EXT_UUID)..."
  mkdir -p "$(dirname "$GNOME_EXT_DST")"
  rm -rf "$GNOME_EXT_DST"
  cp -a "$SCRIPT_DIR/gnome-extension/$GNOME_EXT_UUID" "$GNOME_EXT_DST"
  if command -v gsettings >/dev/null 2>&1 && gsettings writable org.gnome.shell enabled-extensions >/dev/null 2>&1; then
    python3 -c '
import ast, subprocess
uuid = "betterjoy@undecimer.github.io"
raw = subprocess.check_output(["gsettings", "get", "org.gnome.shell", "enabled-extensions"], text=True).strip()
items = [] if raw.startswith("@as ") else list(ast.literal_eval(raw))
if uuid not in items:
    items.append(uuid)
    subprocess.check_call(["gsettings", "set", "org.gnome.shell", "enabled-extensions", str(items)])
' >/dev/null 2>&1 || true
  fi
fi

if [[ -d "$SCRIPT_DIR/kde-plasmoid/org.betterjoy.plasma" ]]; then
  PLASMOID_DST="$HOME/.local/share/plasma/plasmoids/org.betterjoy.plasma"
  echo "==> Installing KDE Plasma 6 applet (org.betterjoy.plasma)..."
  mkdir -p "$(dirname "$PLASMOID_DST")"
  rm -rf "$PLASMOID_DST"
  cp -a "$SCRIPT_DIR/kde-plasmoid/org.betterjoy.plasma" "$PLASMOID_DST"
fi

if [[ "$INSTALL_UDEV" -eq 1 ]]; then
  echo "==> Installing udev rules (/etc/udev/rules.d/70-betterjoy.rules + 99-betterjoy-uinput.rules)..."
  UDEV_CMD="rm -f /etc/udev/rules.d/99-betterjoy.rules && install -m 0644 '$SCRIPT_DIR/udev/70-betterjoy.rules' /etc/udev/rules.d/70-betterjoy.rules && install -m 0644 '$SCRIPT_DIR/udev/99-betterjoy-uinput.rules' /etc/udev/rules.d/99-betterjoy-uinput.rules && mkdir -p /etc/modules-load.d && printf 'uinput\nuhid\n' > /etc/modules-load.d/betterjoy.conf && chmod 0644 /etc/modules-load.d/betterjoy.conf && (modprobe uinput || true) && (modprobe uhid || true) && udevadm control --reload-rules && (udevadm trigger --subsystem-match=misc --subsystem-match=hidraw --subsystem-match=usb --subsystem-match=input || true) && (udevadm settle --timeout=3 || true)"
  if [[ "${EUID:-$(id -u)}" -eq 0 ]]; then
    sh -c "$UDEV_CMD"
  elif command -v pkexec >/dev/null 2>&1; then
    pkexec sh -c "$UDEV_CMD"
  else
    sudo sh -c "$UDEV_CMD"
  fi
fi

echo "==> Done! Run 'betterjoy doctor' to verify your system, or launch 'betterjoy-gui'."
EOF
chmod +x "$BUNDLE_DIR/install.sh"

echo "==> Creating archive $OUT_ROOT/${PKG_NAME}.tar.gz..."
tar -C "$OUT_ROOT" -czf "$OUT_ROOT/${PKG_NAME}.tar.gz" "$PKG_NAME"
(
  cd "$OUT_ROOT"
  sha256sum "${PKG_NAME}.tar.gz" > "${PKG_NAME}.tar.gz.sha256"
)

ls -lh "$OUT_ROOT/${PKG_NAME}.tar.gz" "$OUT_ROOT/${PKG_NAME}.tar.gz.sha256"
cat "$OUT_ROOT/${PKG_NAME}.tar.gz.sha256"
