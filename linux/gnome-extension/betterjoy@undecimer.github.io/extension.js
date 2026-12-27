// SPDX-License-Identifier: MIT
// BetterJoy2 Quick Settings extension for GNOME Shell 45-51.

import Gio from 'gi://Gio';
import GLib from 'gi://GLib';
import GObject from 'gi://GObject';

import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import * as PopupMenu from 'resource:///org/gnome/shell/ui/popupMenu.js';
import * as QuickSettings from 'resource:///org/gnome/shell/ui/quickSettings.js';
import { Extension } from 'resource:///org/gnome/shell/extensions/extension.js';

import { callDaemonIpc } from './ipc.js';
import { resolveLang, t, batteryLabel } from './i18n.js';

const GLOBAL_MODES = [
    { tag: 'xbox360', key: 'mode_xbox360', short: 'X360' },
    { tag: 'switchpro', key: 'mode_switchpro', short: 'Switch Pro' },
    { tag: 'dualsense', key: 'mode_dualsense', short: 'DualSense' },
    { tag: 'ds4', key: 'mode_ds4', short: 'DS4' },
    { tag: 'none', key: 'mode_none', short: 'DSU Only' },
];

const CYCLE_MODES = ['default', 'xbox360', 'switchpro', 'dualsense', 'ds4', 'none'];

function formatModeShort(lang, mode, hasOverride = false) {
    const key = String(mode || 'xbox360').toLowerCase();
    const label = GLOBAL_MODES.find((m) => m.tag === key)?.short
        ?? (key === 'default' ? t(lang, 'mode_default') : 'X360');
    return hasOverride ? `${label}*` : label;
}

function nextCycleMode(currentOverride) {
    const cur = currentOverride ? String(currentOverride).toLowerCase() : 'default';
    const idx = CYCLE_MODES.indexOf(cur);
    return CYCLE_MODES[(idx + 1) % CYCLE_MODES.length];
}

function launchBetterJoyGui() {
    try {
        const appInfo = Gio.DesktopAppInfo.new('betterjoy.desktop');
        if (appInfo) {
            appInfo.launch([], null);
            return;
        }
    } catch {
        // Fallback to user binary path below.
    }

    try {
        const home = GLib.get_home_dir();
        const binPath = GLib.build_filenamev([home, '.local', 'bin', 'betterjoy-gui']);
        Gio.Subprocess.new([binPath], Gio.SubprocessFlags.NONE);
    } catch (e) {
        Main.notify('BetterJoy2', `Could not launch betterjoy-gui: ${e.message}`);
    }
}

async function openBetterJoyGui(isRunning) {
    if (isRunning) {
        const resp = await callDaemonIpc({ Method: 'ui.show' }, 2);
        if (resp && resp.Ok && resp.Data?.shown) {
            return;
        }
    }
    launchBetterJoyGui();
}

function groupControllers(controllers) {
    const byPath = new Map();
    for (const c of controllers) {
        byPath.set(c.Path, c);
    }

    const ordered = [...controllers].sort((a, b) => {
        const pa = a.PlayerNumber > 0 ? a.PlayerNumber : (a.PadId + 1);
        const pb = b.PlayerNumber > 0 ? b.PlayerNumber : (b.PadId + 1);
        return pa !== pb ? pa - pb : a.PadId - b.PadId;
    });

    const seen = new Set();
    const groups = [];
    for (const c of ordered) {
        if (seen.has(c.Path)) continue;
        seen.add(c.Path);

        if (c.IsJoined && c.JoinedWith && c.JoinedWith !== c.Path && byPath.has(c.JoinedWith)) {
            const other = byPath.get(c.JoinedWith);
            if (!seen.has(other.Path)) {
                seen.add(other.Path);
                const left = c.IsLeft ? c : other;
                const right = c.IsLeft ? other : c;
                const playerNumber = c.PlayerNumber > 0 ? c.PlayerNumber : Math.min(left.PadId, right.PadId) + 1;
                groups.push({ playerNumber, primary: left, secondary: right });
                continue;
            }
        }

        groups.push({
            playerNumber: c.PlayerNumber > 0 ? c.PlayerNumber : (c.PadId + 1),
            primary: c,
            secondary: null,
        });
    }
    return groups;
}

const BetterJoyToggle = GObject.registerClass(
    class BetterJoyToggle extends QuickSettings.QuickMenuToggle {
        _init(extensionPath) {
            const iconPath = GLib.build_filenamev([extensionPath, 'icons', 'betterjoy-symbolic.svg']);
            this._gicon = new Gio.FileIcon({ file: Gio.File.new_for_path(iconPath) });

            super._init({
                title: 'BetterJoy2',
                subtitle: 'Stopped',
                gicon: this._gicon,
                toggleMode: false,
            });

            this._destroyed = false;
            this._pairing = false;
            this._lastStatus = null;
            this._globalMode = 'xbox360';
            this._lang = resolveLang('auto');
            this._lastRenderSig = '';

            this.connect('clicked', () => {
                Main.panel.statusArea.quickSettings.menu?.close();
                openBetterJoyGui(this._lastStatus !== null);
            });

            this._menuStateId = this.menu.connect('open-state-changed', (_m, isOpen) => {
                if (isOpen) {
                    this.refresh();
                }
            });

            this._modeSection = new PopupMenu.PopupMenuSection();
            this._controllersSection = new PopupMenu.PopupMenuSection();
            this._actionsSection = new PopupMenu.PopupMenuSection();

            this.menu.addMenuItem(this._modeSection);
            this.menu.addMenuItem(new PopupMenu.PopupSeparatorMenuItem());
            this.menu.addMenuItem(this._controllersSection);
            this.menu.addMenuItem(new PopupMenu.PopupSeparatorMenuItem());
            this.menu.addMenuItem(this._actionsSection);

            this._buildActionsSection();
            this._render();
        }

        get isActiveWithControllers() {
            return Array.isArray(this._lastStatus?.Controllers) && this._lastStatus.Controllers.length > 0;
        }

        async refresh() {
            if (this._destroyed) {
                return;
            }

            const statusResp = await callDaemonIpc({ Method: 'status' }, 2);
            if (this._destroyed) {
                return;
            }

            if (!statusResp || !statusResp.Ok || !statusResp.Data) {
                this._lastStatus = null;
                this._render();
                return;
            }

            this._lastStatus = statusResp.Data;

            const cfgResp = await callDaemonIpc({ Method: 'config.get' }, 2);
            if (this._destroyed) {
                return;
            }

            if (cfgResp && cfgResp.Ok && cfgResp.Data) {
                const cfg = cfgResp.Data;
                this._lang = resolveLang(cfg.Language || 'auto');
                const om = cfg.OutputMode;
                if (om) {
                    this._globalMode = String(om).toLowerCase();
                } else if (String(cfg.ShowAsDS4).toLowerCase() === 'true' && String(cfg.ShowAsXInput).toLowerCase() !== 'true') {
                    this._globalMode = 'ds4';
                } else if (String(cfg.ShowAsXInput).toLowerCase() !== 'true' && String(cfg.ShowAsDS4).toLowerCase() !== 'true') {
                    this._globalMode = 'none';
                } else {
                    this._globalMode = 'xbox360';
                }
            }

            this._render();
        }

        _buildActionsSection() {
            this._actionsSection.removeAll();

            const pairItem = new PopupMenu.PopupMenuItem(
                t(this._lang, this._pairing ? 'scanning' : 'pair'),
            );
            pairItem.setSensitive(!this._pairing && this._lastStatus !== null);
            pairItem.connect('activate', () => this._runPair());
            this._actionsSection.addMenuItem(pairItem);

            const openItem = new PopupMenu.PopupMenuItem(t(this._lang, 'open_app'));
            openItem.connect('activate', () => {
                Main.panel.statusArea.quickSettings.menu?.close();
                openBetterJoyGui(this._lastStatus !== null);
            });
            this._actionsSection.addMenuItem(openItem);

            if (this._lastStatus !== null) {
                const quitItem = new PopupMenu.PopupMenuItem(t(this._lang, 'quit_app'));
                quitItem.connect('activate', () => {
                    Main.panel.statusArea.quickSettings.menu?.close();
                    this._runQuit();
                });
                this._actionsSection.addMenuItem(quitItem);
            }
        }

        async _runQuit() {
            if (this._destroyed) {
                return;
            }
            await callDaemonIpc({ Method: 'shutdown' }, 3);
            if (this._destroyed) {
                return;
            }
            this._lastStatus = null;
            this._render();
            GLib.timeout_add(GLib.PRIORITY_DEFAULT, 400, () => {
                if (!this._destroyed) {
                    this.refresh();
                }
                return GLib.SOURCE_REMOVE;
            });
        }

        async _setGlobalMode(modeTag) {
            this._globalMode = modeTag;
            await callDaemonIpc({ Method: 'config.set', Arg1: 'OutputMode', Arg2: modeTag }, 3);
            await this.refresh();
        }

        async _cycleControllerMode(ctrl) {
            const nextMode = nextCycleMode(ctrl.OutputModeOverride);
            await callDaemonIpc({ Method: 'controller.mode', Arg1: ctrl.Path, Arg2: nextMode }, 3);
            await this.refresh();
        }

        async _runControllerAction(method, path) {
            await callDaemonIpc({ Method: method, Arg1: path }, 3);
            await this.refresh();
        }

        async _runPair() {
            if (this._pairing || this._destroyed) {
                return;
            }

            this._pairing = true;
            this._buildActionsSection();
            Main.notify('BetterJoy2', t(this._lang, 'scan_notify'));

            const resp = await callDaemonIpc({ Method: 'pair', TimeoutSec: 15 }, 20);
            this._pairing = false;
            if (this._destroyed) {
                return;
            }

            if (resp && resp.Ok && resp.Data?.paired) {
                Main.notify('BetterJoy2', t(this._lang, 'paired', resp.Data.paired));
            } else if (resp && !resp.Ok && resp.Error) {
                Main.notify('BetterJoy2', t(this._lang, 'pair_fail', resp.Error));
            } else {
                Main.notify('BetterJoy2', t(this._lang, 'no_pair'));
            }

            this._buildActionsSection();
            await this.refresh();
        }

        _render() {
            if (this._destroyed) {
                return;
            }

            const lang = this._lang;
            const status = this._lastStatus;
            const controllers = Array.isArray(status?.Controllers) ? status.Controllers : [];

            if (!status) {
                this.checked = false;
                this.subtitle = t(lang, 'stopped');
                this.menu.setHeader(this._gicon, 'BetterJoy2', t(lang, 'daemon_offline'));
            } else if (controllers.length === 0) {
                this.checked = false;
                this.subtitle = formatModeShort(lang, this._globalMode);
                const dsuText = t(lang, status.MotionServerRunning ? 'dsu_on' : 'dsu_off');
                this.menu.setHeader(this._gicon, 'BetterJoy2', `${status.Version || ''} · ${dsuText}`);
            } else {
                this.checked = true;
                const grouped = groupControllers(controllers);
                const first = grouped[0];
                const modeLabel = formatModeShort(lang, first.primary.EffectiveOutputMode, Boolean(first.primary.OutputModeOverride));
                const b1 = batteryLabel(lang, first.primary.Battery, first.primary.BatteryPercent);
                const pText = grouped.length === 1 ? t(lang, 'player_one') : t(lang, 'player_many', grouped.length);
                this.subtitle = grouped.length === 1
                    ? (first.secondary
                        ? `${modeLabel} · L:${b1} R:${batteryLabel(lang, first.secondary.Battery, first.secondary.BatteryPercent)}`
                        : `${modeLabel} · ${b1}${first.primary.Charging ? ' ⚡' : ''}`)
                    : `${pText} · ${formatModeShort(lang, this._globalMode)}`;
                const dsuText = t(lang, status.MotionServerRunning ? 'dsu_on' : 'dsu_off');
                this.menu.setHeader(
                    this._gicon,
                    'BetterJoy2',
                    `${status.Version || ''} · ${pText} · ${dsuText}`,
                );
            }

            const sig = JSON.stringify({
                lang,
                online: status !== null,
                mode: this._globalMode,
                pairing: this._pairing,
                controllers: controllers.map((c) => [
                    c.Path, c.PlayerNumber, c.PadId, c.Name, c.Transport, c.Battery, c.BatteryPercent,
                    c.Charging, c.IsJoined, c.JoinedWith, c.IsJoycon, c.EffectiveOutputMode, c.OutputModeOverride,
                ]),
            });

            if (sig === this._lastRenderSig) {
                return;
            }
            this._lastRenderSig = sig;

            this._modeSection.removeAll();
            for (const mode of GLOBAL_MODES) {
                const item = new PopupMenu.PopupMenuItem(t(lang, mode.key));
                item.setOrnament(
                    this._globalMode === mode.tag
                        ? PopupMenu.Ornament.CHECK
                        : PopupMenu.Ornament.NONE,
                );
                item.setSensitive(status !== null);
                item.connect('activate', () => this._setGlobalMode(mode.tag));
                this._modeSection.addMenuItem(item);
            }

            this._controllersSection.removeAll();
            if (!status) {
                const offItem = new PopupMenu.PopupMenuItem(t(lang, 'start_prompt'));
                offItem.setSensitive(false);
                offItem.label?.add_style_class_name('betterjoy-qs-empty');
                this._controllersSection.addMenuItem(offItem);
            } else if (controllers.length === 0) {
                const emptyItem = new PopupMenu.PopupMenuItem(t(lang, 'empty'));
                emptyItem.setSensitive(false);
                emptyItem.label?.add_style_class_name('betterjoy-qs-empty');
                this._controllersSection.addMenuItem(emptyItem);
            } else {
                const grouped = groupControllers(controllers);
                for (const g of grouped) {
                    const c = g.primary;
                    const modeShort = formatModeShort(lang, c.EffectiveOutputMode, Boolean(c.OutputModeOverride));
                    const title = g.secondary
                        ? t(lang, String(c.Type).includes('2') ? 'pair_jc2' : 'pair_jc')
                        : c.Name;
                    const bl = batteryLabel(lang, c.Battery, c.BatteryPercent);
                    const battery = g.secondary
                        ? `L: ${bl}${c.Charging ? ' ⚡' : ''} · R: ${batteryLabel(lang, g.secondary.Battery, g.secondary.BatteryPercent)}${g.secondary.Charging ? ' ⚡' : ''}`
                        : `${bl}${c.Charging ? ' ⚡' : ''}`;
                    const label = `P${g.playerNumber} · ${title} (${c.Transport} · ${battery} · ${modeShort})`;
                    const ctrlItem = new PopupMenu.PopupMenuItem(label);
                    ctrlItem.connect('activate', () => {
                        this._runControllerAction('locate', c.Path);
                        if (g.secondary) {
                            this._runControllerAction('locate', g.secondary.Path);
                        }
                    });
                    this._controllersSection.addMenuItem(ctrlItem);

                    const nextShort = formatModeShort(lang, nextCycleMode(c.OutputModeOverride));
                    const cycleItem = new PopupMenu.PopupMenuItem(`   ↳ ${t(lang, 'cycle_mode')} → ${nextShort}`);
                    cycleItem.label?.add_style_class_name('betterjoy-qs-subitem');
                    cycleItem.connect('activate', () => this._cycleControllerMode(c));
                    this._controllersSection.addMenuItem(cycleItem);

                    if (c.IsJoycon) {
                        const joinItem = new PopupMenu.PopupMenuItem(
                            `   ↳ ${t(lang, g.secondary || c.IsJoined ? 'split_pair' : 'join_pair')}`,
                        );
                        joinItem.label?.add_style_class_name('betterjoy-qs-subitem');
                        joinItem.connect('activate', () => this._runControllerAction('join', c.Path));
                        this._controllersSection.addMenuItem(joinItem);
                    }
                }
            }

            this._buildActionsSection();
        }

        destroy() {
            this._destroyed = true;
            if (this._menuStateId) {
                this.menu.disconnect(this._menuStateId);
                this._menuStateId = 0;
            }
            super.destroy();
        }
    },
);

const BetterJoyIndicator = GObject.registerClass(
    class BetterJoyIndicator extends QuickSettings.SystemIndicator {
        _init(extensionPath) {
            super._init();

            const iconPath = GLib.build_filenamev([extensionPath, 'icons', 'betterjoy-symbolic.svg']);
            this._panelIcon = this._addIndicator();
            this._panelIcon.gicon = new Gio.FileIcon({ file: Gio.File.new_for_path(iconPath) });
            this._panelIcon.visible = false;

            this._toggle = new BetterJoyToggle(extensionPath);
            this.quickSettingsItems.push(this._toggle);

            this._refreshAndSync();
            this._timerId = GLib.timeout_add_seconds(GLib.PRIORITY_DEFAULT, 2, () => {
                this._refreshAndSync();
                return GLib.SOURCE_CONTINUE;
            });
        }

        async _refreshAndSync() {
            if (!this._toggle) {
                return;
            }
            await this._toggle.refresh();
            if (this._panelIcon && this._toggle) {
                this._panelIcon.visible = this._toggle.isActiveWithControllers;
            }
        }

        destroy() {
            if (this._timerId) {
                GLib.source_remove(this._timerId);
                this._timerId = 0;
            }
            this._toggle?.destroy();
            this._toggle = null;
            super.destroy();
        }
    },
);

export default class BetterJoyQuickSettingsExtension extends Extension {
    enable() {
        this._indicator = new BetterJoyIndicator(this.path);
        Main.panel.statusArea.quickSettings.addExternalIndicator(this._indicator);
    }

    disable() {
        this._indicator?.destroy();
        this._indicator = null;
    }
}
