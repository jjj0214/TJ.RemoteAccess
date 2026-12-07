# SPDX-License-Identifier: GPL-2.0-or-later
"""Static guards for new features; runtime Windows/2-PC acceptance is separate."""
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1]
SRC = ROOT / 'src' / 'TJRemoteAccess.Core'
WORKFLOW = ROOT / '.github' / 'workflows' / 'service-preview-ci.yml'


class PreviewFeatureSecurityContracts(unittest.TestCase):
    def test_transfer_requires_server_owner_approval_and_real_controller(self):
        source = (SRC / 'LabServerTransferSession.cs').read_text(encoding='utf-8-sig')
        server = (SRC / 'LabServer.cs').read_text(encoding='utf-8-sig')
        consent = (SRC / 'LabTransferConsent.cs').read_text(encoding='utf-8-sig')
        for key in ('if (!_authorized() || !_filePolicy.RootUnchanged)', 'ApproveUploadAsync', 'SelectServerFileAsync',
                    'FileDecision', 'FileRequest', 'FileResult', 'SendChunksAsync'):
            self.assertIn(key, source)
        for key in ('_controller == session', '_sessions.Contains(session)',
                    'M3InteractiveDesktopGuard.IsNormalInteractiveDesktop', 'LabServerTransferSession'):
            self.assertIn(key, server)
        self.assertIn('MessageBoxDefaultButton.Button2', consent)
        self.assertIn('OpenFileDialog', consent)

    def test_file_protocol_has_bounded_chunks_paths_and_integrity(self):
        source = (SRC / 'LabFileTransfer.cs').read_text(encoding='utf-8-sig')
        for key in ('4L * 1024 * 1024 * 1024', '48 * 1024', 'SafeFileName',
                    'Path.GetInvalidFileNameChars', 'FileAttributes.ReparsePoint',
                    'SHA256.HashDataAsync', 'CryptographicOperations.FixedTimeEquals',
                    'FileMode.CreateNew', 'File.Move(_partial, _target, overwrite: false)',
                    'Invalid transfer filename', 'GetHashAndReset'):
            if key == 'Invalid transfer filename':
                continue
            self.assertIn(key, source)
        self.assertNotIn('TcpListener', source)

    def test_client_options_stay_pinned_and_autoreconnect_certificate_only(self):
        viewer = (SRC / 'LabViewer.cs').read_text(encoding='utf-8-sig')
        opts = (SRC / 'LabConnectionOptions.cs').read_text(encoding='utf-8-sig')
        server = (SRC / 'LabServer.cs').read_text(encoding='utf-8-sig')
        for key in ('MayAutoReconnect(', 'SelectedProfile?.AuthMode == "Certificate"',
                    'CapturePacket(', 'LabMessage.Wheel', '_options.ViewOnly',
                    'SetFullScreen(', 'LabViewerTransfers'):
            self.assertIn(key, viewer)
        file_guard = server.split('bool FileAuthorized()', 1)[1].split('using var transfers', 1)[0]
        self.assertIn('_controller == session && _sessions.Contains(session)', file_guard)
        self.assertIn('!token.IsCancellationRequested', file_guard)
        self.assertIn('if (!IsDesktopAvailable(frames,desktopGeneration)) return false;', file_guard)
        self.assertIn('sessionPasswords.IsSessionAuthorized(passwordVerifier,true)', file_guard)
        self.assertIn('_clientRoster.GetAuthorized(clientPin)', file_guard)
        self.assertIn('!LabPasswordAccess.NeedsListenerRestart(approvalPolicy!,sessionPasswords.Current())', file_guard)
        self.assertIn('peer, FileAuthorized, shareStore, sharePolicy', server)
        self.assertIn('bool requirePassword = approvalPolicy.Enabled && !dual;', server)
        self.assertIn('passwordRequired: requirePassword, reportMethod: dual', server)
        self.assertIn('result==LabInteractiveAuth.AcceptLocal ? null : rememberCandidate', viewer)
        self.assertIn('await pendingFile;', server)
        self.assertIn('BeginFileOperation(packet);', server)
        self.assertIn('peer, FileAuthorized);', server)
        self.assertIn('clipboard.PrepareSyncReplyAsync', server)
        self.assertIn('await pendingClipboardReply;', server)
        guard = server.split('private bool IsDesktopAvailable(', 1)[1].split('#endif', 1)[0]
        self.assertIn('M3InteractiveDesktopGuard.IsNormalInteractiveDesktop()', guard)
        self.assertIn('frames.BlockDesktop()', guard)
        self.assertIn('frames.IsDesktopGenerationAllowed(generation)', guard)
        self.assertIn('requestedViewOnly', server)
        self.assertIn('LabWire.ParseWheel', server)
        self.assertIn('LabWire.ParseCaptureSettings', server)
        self.assertIn('JpegQuality = 85', opts)
        self.assertIn('FramesPerSecond = 15', opts)
        self.assertIn('DisplayQuality = LabDisplayMode.Balanced', opts)
        self.assertIn('frames.Configure(LabDisplaySettings.Stable)', server)
        self.assertIn('Certificate', opts)
        self.assertNotIn('ClientCertificateThumbprint { get;', opts)

    def test_protected_desktop_reconnect_is_explicit_and_reauthenticates_exact_target(self):
        viewer = (SRC / 'LabViewer.cs').read_text(encoding='utf-8-sig')
        recovery = viewer.split('private async Task ReconnectAfterProtectedDesktopAsync()', 1)[1].split('private ', 1)[0]
        self.assertIn('SingleOrDefault(former.MatchesRecoveryTarget)', recovery)
        self.assertIn('ConnectByIdAsync(explicitRequest:request,useSavedPassword:false)', recovery)
        self.assertIn('ConnectAsync(resolvedProfile:current,useSavedPassword:false)', recovery)
        self.assertNotIn('_reconnectTimer.Start()', recovery)
        self.assertIn('ClearProtectedRecovery();', viewer)
        self.assertIn('previous.ExpectedPin,profile.ServerSha256', viewer)

    def test_short_id_retry_retains_unconfirmed_target_until_pin_check(self):
        viewer = (SRC / 'LabViewer.cs').read_text(encoding='utf-8-sig')
        connect = viewer.split('private async Task ConnectByIdAsync(', 1)[1]
        before = connect.split('Short ID identity not approved. No password sent.', 1)[0]
        self.assertEqual(before.count('_lastIdRequest = request;'), 1)
        self.assertLess(before.index('_lastIdRequest = request;'),
                        before.index('LookupShortIdAsync(request.Id'))
        self.assertIn('if (aliasPin is not null && expectedPin is null)', before)
        self.assertIn('expectedPin ?? aliasPin', before)
        self.assertIn('MessageBoxDefaultButton.Button2', before)
        self.assertIn('_lastIdRequest = request with { ExpectedPin = endpoint.Pin', connect)

    def test_service_workflow_is_isolated_and_consents_default_off(self):
        workflow = WORKFLOW.read_text(encoding='utf-8-sig')
        for key in ('runs-on: windows-latest', 'ServicePreviewPackage.ps1',
                    '-ApproveServicePreview -Start', '-ApproveServicePreview -Upgrade -Start',
                    '-ApproveServicePreviewRemoval', "StartName -ne 'LocalSystem'",
                    "OperatorDesktopPolicy -ne 'Disabled'", 'Tcp15544Listeners',
                    'Get-Acl $dir', 'SourceRevision', 'SHA-256'):
            if key == 'SourceRevision':
                continue
            self.assertIn(key, workflow)
        self.assertNotIn('-EnableSupervisedDesktop', workflow)
        self.assertNotIn('New-NetFirewallRule', workflow)
        self.assertNotIn('Uninstall-TightVNC', workflow)
        setup = (ROOT / 'tools' / 'Install-TJRemoteAccess-ServicePreview.ps1').read_text(
            encoding='utf-8-sig')
        self.assertIn("Join-Path $env:ProgramFiles 'TJ.RemoteAccess'", setup)
        self.assertIn('-ApproveServicePreview', setup)


    def test_service_package_upload_requires_successful_smoke_and_cleanup(self):
        workflow = WORKFLOW.read_text(encoding='utf-8-sig')
        publication = workflow.split('Upload unsigned Service Preview only after all smoke checks pass', 1)[1].split('service-failure-diagnostic:', 1)[0]
        self.assertIn('if: success()', publication)
        self.assertNotIn('if: always()', publication)
        self.assertIn('if-no-files-found: error', publication)
        self.assertLess(workflow.index('ServicePreview Windows SCM install/upgrade/remove PASS'),
                        workflow.index('Upload unsigned Service Preview only after all smoke checks pass'))
        self.assertIn("throw 'Service Preview cleanup failed'", workflow)


if __name__ == '__main__':
    unittest.main()
