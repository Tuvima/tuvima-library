import json
import threading
import unittest
from http.client import HTTPConnection
from unittest.mock import patch
from uuid import UUID

from open_audio import Library, pilot


class LocalClientTests(unittest.TestCase):
    def setUp(self):
        self.key = "unit-test-profile-local-only-key"
        self.library = Library(1, "never-forward")
        self.server = pilot(0, self.key, self.library)
        threading.Thread(target=self.server.serve_forever, daemon=True).start()
        self.addCleanup(self.server.server_close)
        self.addCleanup(self.server.shutdown)
        self.asset = str(UUID(int=10))
        self.manifest = dict(assetId=self.asset, sourceExtension=".flac", isVault=False,
                             directPlaySupported=True, mediaType="Music")

    def request(self, method, query="", key=None):
        client = HTTPConnection("127.0.0.1", self.server.server_port, timeout=3)
        try:
            client.request("GET", f"/rest/{method}.view?f=json&apiKey={key or self.key}&{query}")
            response = client.getresponse()
            return json.load(response)["subsonic-response"]
        finally:
            client.close()

    @patch("open_audio.HTTPConnection")
    def test_engine_stream_uses_direct_route_with_only_the_profile_and_byte_range(self, connection):
        upstream = connection.return_value
        upstream.getresponse.return_value.status = 206
        with self.library.get("stream/" + self.asset, "bytes=3-"):
            upstream.request.assert_called_once_with("GET", "/stream/" + self.asset,
                headers={"Authorization": "Bearer never-forward", "Range": "bytes=3-"})

    def test_key_and_no_edits(self):
        self.assertEqual(self.request("ping", key="wrong")["error"]["code"], 40)
        self.assertEqual(self.request("ping")["status"], "ok")
        self.assertEqual(self.request("createPlaylist")["error"]["code"], 70)

    def test_vault_access_and_music_eligibility_checked_again_for_stream(self):
        card = dict(assetId=self.asset, mediaType="Music", title="Test")
        with patch.object(self.library, "read", side_effect=[dict(catalog=[card]), self.manifest,
                                                           dict(self.manifest, isVault=True)]):
            songs = self.request("search3", "query=test")["searchResult3"]["song"]
            self.assertEqual(songs[0]["id"], self.asset)
            self.assertEqual(self.request("stream", "id=" + self.asset)["error"]["code"], 70)

    def test_denied_unknown_vault_state_video_and_mismatched_identity_are_hidden(self):
        card = dict(assetId=self.asset, mediaType="Music", title="Test")
        for facts in [ValueError(), dict(self.manifest, isVault=None), dict(self.manifest, mediaType="Movies"),
                      dict(self.manifest, assetId=str(UUID(int=12)))]:
            with patch.object(self.library, "read", side_effect=[dict(catalog=[card]), facts]):
                self.assertEqual(self.request("search3")["searchResult3"]["song"], [])
