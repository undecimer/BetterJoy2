import QtQuick
import QtQuick.Layouts
import org.kde.plasma.core as PlasmaCore
import org.kde.plasma.plasmoid
import org.kde.plasma.components as PlasmaComponents
import org.kde.plasma.plasma5support as Plasma5Support
import org.kde.kirigami as Kirigami

PlasmoidItem {
    id: root

    property var statusData: null
    property string cliPath: "$HOME/.local/bin/betterjoy"
    property string guiPath: "$HOME/.local/bin/betterjoy-gui"

    readonly property var controllers: (statusData && statusData.Controllers) ? statusData.Controllers : []
    readonly property var displayItems: groupControllers(controllers)
    readonly property int controllerCount: displayItems.length
    readonly property bool daemonOnline: statusData !== null

    readonly property var outputModes: [
        { tag: "xbox360", label: "X360" },
        { tag: "switchpro", label: "Switch Pro" },
        { tag: "dualsense", label: "DualSense" },
        { tag: "ds4", label: "DS4" },
        { tag: "none", label: "DSU" }
    ]

    switchWidth: Kirigami.Units.gridUnit * 14
    switchHeight: Kirigami.Units.gridUnit * 10
    toolTipMainText: "BetterJoy2"
    toolTipSubText: !daemonOnline
        ? "Daemon not running"
        : (controllerCount === 0 ? "No controllers connected" : controllerCount + " controller(s) connected")

    Plasmoid.icon: "betterjoy-symbolic"
    Plasmoid.status: controllerCount > 0 ? PlasmaCore.Types.ActiveStatus : PlasmaCore.Types.PassiveStatus

    Plasma5Support.DataSource {
        id: execSource
        engine: "executable"
        connectedSources: []

        onNewData: function(sourceName, data) {
            var stdout = data["stdout"] || ""
            var exitCode = data["exit code"]

            if (sourceName.indexOf("status --json") !== -1) {
                if (exitCode === 0 && stdout.trim().length > 0) {
                    try {
                        root.statusData = JSON.parse(stdout)
                    } catch (e) {
                        root.statusData = null
                    }
                } else {
                    root.statusData = null
                }
            } else {
                refreshTimer.restart()
                root.pollStatus()
            }

            disconnectSource(sourceName)
        }
    }

    function runCmd(cmd) {
        execSource.connectSource(cmd)
    }

    function pollStatus() {
        runCmd(cliPath + " status --json")
    }

    function shQuote(str) {
        return "'" + String(str).replace(/'/g, "'\\''") + "'"
    }

    function nextMode(curOverride) {
        var order = ["default", "xbox360", "switchpro", "dualsense", "ds4", "none"]
        var cur = curOverride ? String(curOverride).toLowerCase() : "default"
        var idx = order.indexOf(cur)
        return order[(idx + 1) % order.length]
    }

    function fmtBattery(c) {
        var base = (c.BatteryPercent >= 0) ? (c.Battery + " (" + c.BatteryPercent + "%)") : c.Battery
        return base + (c.Charging ? " ⚡" : "")
    }

    function groupControllers(list) {
        if (!list || list.length === 0) return []
        var byPath = {}
        for (var i = 0; i < list.length; i++) byPath[list[i].Path] = list[i]
        var seen = {}
        var out = []
        for (var j = 0; j < list.length; j++) {
            var c = list[j]
            if (seen[c.Path]) continue
            seen[c.Path] = true
            var pNum = c.PlayerNumber > 0 ? c.PlayerNumber : (c.PadId + 1)
            if (c.IsJoined && c.JoinedWith && c.JoinedWith !== c.Path && byPath[c.JoinedWith] && !seen[c.JoinedWith]) {
                var o = byPath[c.JoinedWith]
                seen[o.Path] = true
                var left = c.IsLeft ? c : o
                var right = c.IsLeft ? o : c
                out.push({
                    playerNumber: pNum,
                    primary: left,
                    secondary: right,
                    title: String(left.Type).indexOf("2") !== -1 ? "Joy-Con 2 Pair" : "Joy-Con Pair",
                    battery: "L:" + fmtBattery(left) + " R:" + fmtBattery(right)
                })
            } else {
                out.push({
                    playerNumber: pNum,
                    primary: c,
                    secondary: null,
                    title: c.Name,
                    battery: fmtBattery(c)
                })
            }
        }
        return out
    }

    Timer {
        id: refreshTimer
        interval: 3000
        running: true
        repeat: true
        triggeredOnStart: true
        onTriggered: root.pollStatus()
    }

    compactRepresentation: MouseArea {
        onClicked: root.expanded = !root.expanded

        Kirigami.Icon {
            anchors.fill: parent
            anchors.margins: Kirigami.Units.smallSpacing / 2
            source: "betterjoy-symbolic"
            active: root.controllerCount > 0
        }
    }

    fullRepresentation: ColumnLayout {
        Layout.preferredWidth: Kirigami.Units.gridUnit * 20
        Layout.minimumWidth: Kirigami.Units.gridUnit * 17
        spacing: Kirigami.Units.smallSpacing

        // Header
        RowLayout {
            Layout.fillWidth: true
            spacing: Kirigami.Units.smallSpacing

            Kirigami.Icon {
                source: "betterjoy-symbolic"
                Layout.preferredWidth: Kirigami.Units.iconSizes.smallMedium
                Layout.preferredHeight: Kirigami.Units.iconSizes.smallMedium
            }

            ColumnLayout {
                Layout.fillWidth: true
                spacing: 0

                Kirigami.Heading {
                    level: 4
                    text: "BetterJoy2"
                }

                PlasmaComponents.Label {
                    font.pointSize: Kirigami.Theme.smallFont.pointSize
                    opacity: 0.72
                    text: !root.daemonOnline
                        ? "Daemon offline"
                        : ((root.statusData.Version || "") + " · " + (root.statusData.MotionServerRunning ? "DSU On" : "DSU Off"))
                }
            }

            PlasmaComponents.Button {
                text: "Open"
                icon.name: "window-new-symbolic"
                onClicked: {
                    root.runCmd("nohup " + root.guiPath + " >/dev/null 2>&1 &")
                    root.expanded = false
                }
            }
        }

        Kirigami.Separator {
            Layout.fillWidth: true
        }

        // Global output mode quick buttons
        PlasmaComponents.Label {
            text: "Global Output Mode"
            font.pointSize: Kirigami.Theme.smallFont.pointSize
            opacity: 0.75
        }

        Flow {
            Layout.fillWidth: true
            spacing: Kirigami.Units.smallSpacing

            Repeater {
                model: root.outputModes
                delegate: PlasmaComponents.Button {
                    text: modelData.label
                    enabled: root.daemonOnline
                    onClicked: root.runCmd(root.cliPath + " mode global " + modelData.tag)
                }
            }
        }

        Kirigami.Separator {
            Layout.fillWidth: true
        }

        // Connected controllers list
        PlasmaComponents.Label {
            text: "Connected Controllers (" + root.controllerCount + ")"
            font.pointSize: Kirigami.Theme.smallFont.pointSize
            opacity: 0.75
        }

        PlasmaComponents.Label {
            visible: !root.daemonOnline || root.controllerCount === 0
            Layout.fillWidth: true
            wrapMode: Text.WordWrap
            opacity: 0.7
            text: !root.daemonOnline
                ? "Launch BetterJoy2 to start bridging Switch 1 & 2 controllers."
                : "No controllers connected yet. Plug in via USB-C or pair over BLE."
        }

        Repeater {
            model: root.displayItems
            delegate: Kirigami.AbstractCard {
                Layout.fillWidth: true
                contentItem: ColumnLayout {
                    spacing: Kirigami.Units.smallSpacing / 2

                    RowLayout {
                        Layout.fillWidth: true
                        PlasmaComponents.Label {
                            Layout.fillWidth: true
                            elide: Text.ElideRight
                            font.bold: true
                            text: "P" + modelData.playerNumber + " · " + modelData.title
                        }
                        PlasmaComponents.Label {
                            font.pointSize: Kirigami.Theme.smallFont.pointSize
                            opacity: 0.8
                            text: modelData.battery
                        }
                    }

                    PlasmaComponents.Label {
                        font.pointSize: Kirigami.Theme.smallFont.pointSize
                        opacity: 0.72
                        text: modelData.primary.Transport + " · " + (modelData.primary.EffectiveOutputMode || "xbox360")
                            + (modelData.primary.OutputModeOverride ? "*" : "")
                    }

                    RowLayout {
                        spacing: Kirigami.Units.smallSpacing
                        PlasmaComponents.Button {
                            text: "Locate"
                            onClicked: {
                                root.runCmd(root.cliPath + " locate " + root.shQuote(modelData.primary.Path))
                                if (modelData.secondary) {
                                    root.runCmd(root.cliPath + " locate " + root.shQuote(modelData.secondary.Path))
                                }
                            }
                        }
                        PlasmaComponents.Button {
                            text: "Cycle Mode"
                            onClicked: root.runCmd(root.cliPath + " mode " + root.shQuote(modelData.primary.Path) + " " + root.nextMode(modelData.primary.OutputModeOverride))
                        }
                        PlasmaComponents.Button {
                            visible: Boolean(modelData.primary.IsJoycon)
                            text: modelData.secondary || modelData.primary.IsJoined ? "Split" : "Join"
                            onClicked: root.runCmd(root.cliPath + " join " + root.shQuote(modelData.primary.Path))
                        }
                    }
                }
            }
        }

        Kirigami.Separator {
            Layout.fillWidth: true
        }

        // Actions
        RowLayout {
            Layout.fillWidth: true
            spacing: Kirigami.Units.smallSpacing

            PlasmaComponents.Button {
                Layout.fillWidth: true
                text: "Pair Switch 2 (BLE)"
                icon.name: "bluetooth-symbolic"
                enabled: root.daemonOnline
                onClicked: root.runCmd(root.cliPath + " pair --timeout 15")
            }

            PlasmaComponents.Button {
                text: "Refresh"
                icon.name: "view-refresh-symbolic"
                onClicked: root.pollStatus()
            }

            PlasmaComponents.Button {
                text: "Quit"
                icon.name: "application-exit-symbolic"
                enabled: root.daemonOnline
                onClicked: root.runCmd(root.cliPath + " quit")
            }
        }
    }
}
