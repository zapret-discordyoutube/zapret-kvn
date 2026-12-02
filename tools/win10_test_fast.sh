#!/bin/sh
# The FAST tier of the suite on win10: everything except the tests that start real cores or wait for real servers (RealCoreTests, SupervisorTests, PingTests, TcpRttTests (needs administrator rights, run by win10_admin_test.sh), ServicesTests, HotSwitch..., the live WARP/Amnezia ones).
# The full suite (tools/win10_test.sh with no filter) stays the gate before a stable release and the nightly check; a Dev build is released on this tier plus the tests of the area that changed.
# Usage: tools/win10_test_fast.sh   (prints the totals and every failure)
set -e
cd "$(dirname "$0")/.."
KVN_WIN_BRIEF=1 sh tools/win10_test.sh "FullyQualifiedName!~RealCoreTests&FullyQualifiedName!~TcpRttTests&FullyQualifiedName!~SupervisorTests&FullyQualifiedName!~PingTests&FullyQualifiedName!~ServicesTests&FullyQualifiedName!~HotSwitch&FullyQualifiedName!~Warp&FullyQualifiedName!~Amnezia&FullyQualifiedName!~LiveSession&FullyQualifiedName!~XrayPoolTests&FullyQualifiedName!~SlotsRuntimeTests&FullyQualifiedName!~RuntimeJournalTests&FullyQualifiedName!~SwitchTimingTests&FullyQualifiedName!~RouteCheckRealTests&FullyQualifiedName!~SharingInteropTests&FullyQualifiedName!~LanFirewallTests&FullyQualifiedName!~AutostartTests&FullyQualifiedName!~PrepareRealAppData&FullyQualifiedName!~ReportBridgeTests"
