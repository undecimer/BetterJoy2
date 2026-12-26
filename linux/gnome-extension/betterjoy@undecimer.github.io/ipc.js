// SPDX-License-Identifier: MIT
// Non-blocking async Unix domain socket IPC client for BetterJoy2 daemon/GUI.

import Gio from 'gi://Gio';
import GLib from 'gi://GLib';

const decoder = new TextDecoder('utf-8');
const encoder = new TextEncoder();

export function getSocketPath() {
    const runtimeDir = GLib.getenv('XDG_RUNTIME_DIR') || '/tmp';
    return GLib.build_filenamev([runtimeDir, 'betterjoy.sock']);
}

export function isSocketPresent() {
    return GLib.file_test(getSocketPath(), GLib.FileTest.EXISTS);
}

/**
 * Sends a single JSON-line IPC request to BetterJoy2's Unix socket.
 * Resolves to the parsed IpcResponse object (`{ Ok, Error, Data }`) or `null`
 * if the socket is absent, unreachable, or times out.
 *
 * @param {object} requestObj
 * @param {number} [timeoutSec=3]
 * @returns {Promise<object|null>}
 */
export function callDaemonIpc(requestObj, timeoutSec = 3) {
    const socketPath = getSocketPath();
    if (!GLib.file_test(socketPath, GLib.FileTest.EXISTS)) {
        return Promise.resolve(null);
    }

    return new Promise((resolve) => {
        let settled = false;
        let conn = null;
        let timeoutId = 0;
        const cancellable = new Gio.Cancellable();

        const finish = (value) => {
            if (settled) {
                return;
            }
            settled = true;

            if (timeoutId !== 0) {
                GLib.source_remove(timeoutId);
                timeoutId = 0;
            }

            if (conn) {
                try {
                    conn.close_async(GLib.PRIORITY_DEFAULT, null, () => {});
                } catch {
                    // ignore close errors
                }
                conn = null;
            }

            resolve(value);
        };

        timeoutId = GLib.timeout_add_seconds(GLib.PRIORITY_DEFAULT, Math.max(1, timeoutSec), () => {
            timeoutId = 0;
            cancellable.cancel();
            finish(null);
            return GLib.SOURCE_REMOVE;
        });

        const client = new Gio.SocketClient();
        const address = Gio.UnixSocketAddress.new(socketPath);

        client.connect_async(address, cancellable, (_src, res) => {
            try {
                conn = client.connect_finish(res);
            } catch {
                finish(null);
                return;
            }

            if (settled) {
                return;
            }

            const payload = encoder.encode(`${JSON.stringify(requestObj)}\n`);
            const bytes = new GLib.Bytes(payload);
            const outStream = conn.get_output_stream();

            outStream.write_bytes_async(bytes, GLib.PRIORITY_DEFAULT, cancellable, (_os, writeRes) => {
                try {
                    outStream.write_bytes_finish(writeRes);
                } catch {
                    finish(null);
                    return;
                }

                if (settled) {
                    return;
                }

                const dataIn = new Gio.DataInputStream({
                    base_stream: conn.get_input_stream(),
                    close_base_stream: false,
                });

                dataIn.read_line_async(GLib.PRIORITY_DEFAULT, cancellable, (_ds, readRes) => {
                    try {
                        const [lineBytes] = dataIn.read_line_finish(readRes);
                        if (!lineBytes || lineBytes.length === 0) {
                            finish(null);
                            return;
                        }
                        const text = decoder.decode(lineBytes);
                        finish(JSON.parse(text));
                    } catch {
                        finish(null);
                    }
                });
            });
        });
    });
}
