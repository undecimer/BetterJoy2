#!/usr/bin/env bash
set -euo pipefail

# BetterJoy2 Linux Installer (Fedora / Arch / Ubuntu / SteamOS)
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
INSTALL_DIR="$HOME/.local/lib/betterjoy"
BIN_DIR="$HOME/.local/bin"
APPS_DIR="$HOME/.local/share/applications"
ICON_DIR="$HOME/.local/share/icons/hicolor/256x256/apps"
SYSTEMD_DIR="$HOME/.config/systemd/user"
INSTALL_UDEV=1

for arg in "$@"; do
  case "$arg" in
    --no-udev) INSTALL_UDEV=0 ;;
    *) echo "Unknown option: $arg" >&2; exit 1 ;;
  esac
done

echo "==> Publishing BetterJoy2 Linux CLI & daemon..."
dotnet publish "$REPO_ROOT/BetterJoy.Linux/BetterJoy.Linux.csproj" -c Release -o "$INSTALL_DIR" --no-self-contained

echo "==> Publishing BetterJoy2 Avalonia GUI..."
dotnet publish "$REPO_ROOT/BetterJoy.App/BetterJoy.App.csproj" -c Release -o "$INSTALL_DIR" --no-self-contained

mkdir -p "$BIN_DIR" "$APPS_DIR" "$ICON_DIR" "$SYSTEMD_DIR"

cat > "$BIN_DIR/betterjoy" <<EOF
#!/usr/bin/env bash
exec dotnet "$INSTALL_DIR/betterjoy.dll" "\$@"
EOF
chmod +x "$BIN_DIR/betterjoy"

cat > "$BIN_DIR/betterjoy-gui" <<EOF
#!/usr/bin/env bash
exec dotnet "$INSTALL_DIR/betterjoy-gui.dll" "\$@"
EOF
chmod +x "$BIN_DIR/betterjoy-gui"

echo "==> Installing desktop entry, icon, and user systemd unit..."
sed "s|__HOME__|$HOME|g" "$SCRIPT_DIR/betterjoy.desktop" > "$APPS_DIR/betterjoy.desktop"
cp "$REPO_ROOT/BetterJoy/Icons/pro.png" "$ICON_DIR/betterjoy.png"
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

if [[ "$INSTALL_UDEV" -eq 1 ]]; then
  echo "==> Installing udev rules (/etc/udev/rules.d/70-betterjoy.rules) and loading uinput..."
  if [[ "${EUID:-$(id -u)}" -eq 0 ]]; then
    rm -f /etc/udev/rules.d/70-betterjoy.rules
    install -m 0644 "$SCRIPT_DIR/udev/99-betterjoy.rules" /etc/udev/rules.d/99-betterjoy.rules
    modprobe uinput || true
    udevadm control --reload-rules
    udevadm trigger --subsystem-match=misc --subsystem-match=hidraw --subsystem-match=usb --subsystem-match=input || true
  elif command -v pkexec >/dev/null 2>&1; then
    pkexec sh -c "rm -f /etc/udev/rules.d/70-betterjoy.rules && install -m 0644 '$SCRIPT_DIR/udev/99-betterjoy.rules' /etc/udev/rules.d/99-betterjoy.rules && (modprobe uinput || true) && udevadm control --reload-rules && (udevadm trigger --subsystem-match=misc --subsystem-match=hidraw --subsystem-match=usb --subsystem-match=input || true)"
  else
    sudo sh -c "rm -f /etc/udev/rules.d/70-betterjoy.rules && install -m 0644 '$SCRIPT_DIR/udev/99-betterjoy.rules' /etc/udev/rules.d/99-betterjoy.rules && (modprobe uinput || true) && udevadm control --reload-rules && (udevadm trigger --subsystem-match=misc --subsystem-match=hidraw --subsystem-match=usb --subsystem-match=input || true)"
  fi
fi

echo "==> Done! Run 'betterjoy doctor' to verify your system, or launch 'betterjoy-gui'."
