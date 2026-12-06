"""Unit tests for multi-provider API adapters and flexible endpoint validation."""
import base64
from email.message import Message
import http.client
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import io
import json
import os
from pathlib import Path
import socket
import tempfile
import threading
import time
import unittest
from unittest.mock import patch

import api_adapters as adapters
import combat_trace
import server


class EndpointValidationTests(unittest.TestCase):
    def test_only_canonical_ip_and_lan_names_are_accepted(self):
        for host in ("134744072", "0x08080808", "127.1", "0177.0.0.1", "bad_host", "12-34"):
            with self.subTest(host=host):
                self.assertFalse(adapters.is_local_or_private_host(host))
                with self.assertRaises(adapters.AdapterError):
                    adapters.validate_endpoint_url(f"http://{host}/v1")
        for host in ("localhost.", "gateway.localhost", "gpu-box.", "gpu-2.local"):
            self.assertTrue(adapters.is_local_or_private_host(host))

    def test_reserved_addresses_and_credential_query_names(self):
        for host in ("224.0.0.1", "100.64.0.1", "0.0.0.0", "240.0.0.1", "ff02::1", "64:ff9b::808:808",
                     "::ffff:224.0.0.1", "::ffff:127.0.0.1"):
            with self.subTest(host=host):
                self.assertFalse(adapters.is_public_ip(host))
                literal = "[" + host + "]" if ":" in host else host
                with self.assertRaises(adapters.AdapterError):
                    adapters.validate_download_url("https://" + literal + "/image")
        self.assertTrue(adapters.is_public_ip("::ffff:8.8.8.8"))
        for param in ("x-api-key", "X-Goog-Api-Key", "x_api_key", "x_goog_api_key", "auth", "secret", "password",
                      "sig", "signature"):
            with self.subTest(param=param), self.assertRaises(adapters.AdapterError):
                adapters.validate_endpoint_url("https://gateway.example/v1?" + param + "=redacted")

    def test_allows_https_and_local_or_lan_http_proxies(self):
        for url in (
            "https://api.siliconflow.cn/v1/images/generations",
            "https://my-relay.example.com/v1",
            "https://generativelanguage.googleapis.com/v1beta",
            "http://127.0.0.1:8080/v1",
            "http://localhost:11434/v1",
            "http://192.168.1.50:3000/v1",
            "http://10.0.0.5:8000",
            "http://gateway:8000/v1",
        ):
            with self.subTest(url=url):
                self.assertEqual(adapters.validate_endpoint_url(url), url)

    def test_rejects_public_http_and_invalid_schemes_or_credentials(self):
        for bad in (
            "http://api.example.com/v1",
            "file:///etc/passwd",
            "ftp://127.0.0.1/test",
            "https://user:pass@api.example.com/v1",
            "not-a-url",
        ):
            with self.subTest(bad=bad):
                with self.assertRaises(adapters.AdapterError):
                    adapters.validate_endpoint_url(bad)

    def test_download_url_allows_configured_local_proxy_host(self):
        self.assertEqual(
            adapters.validate_download_url("http://127.0.0.1:8080/img/1.png", allowed_local_hosts=("127.0.0.1",)),
            "http://127.0.0.1:8080/img/1.png",
        )
        with self.assertRaises(adapters.AdapterError):
            adapters.validate_download_url("http://127.0.0.1:8080/img/1.png", allowed_local_hosts=())

    def test_https_download_checks_all_resolved_addresses_before_connecting(self):
        for restricted in ("224.0.0.1", "100.64.0.1", "::ffff:127.0.0.1", "64:ff9b::808:808"):
            family = socket.AF_INET6 if ":" in restricted else socket.AF_INET
            addresses = [(socket.AF_INET, socket.SOCK_STREAM, 0, "", ("8.8.8.8", 443)),
                         (family, socket.SOCK_STREAM, 0, "", (restricted, 443))]
            with self.subTest(ip=restricted), patch.object(server.url_request, "getproxies", return_value={}), \
                    patch.object(socket, "getaddrinfo", return_value=addresses), \
                    patch.object(socket, "create_connection") as connect:
                with self.assertRaisesRegex(server.ServiceError, "必须解析到公网"):
                    server.fetch_image("HTTPS://image.example/fixture.png")
                connect.assert_not_called()

    def test_tun_fake_ip_allowed_only_for_public_domain_not_literal_ip(self):
        self.assertTrue(adapters.is_tun_fake_ip("198.18.0.12"))
        self.assertFalse(adapters.is_public_ip("198.18.0.12"))
        with self.assertRaises(adapters.AdapterError):
            adapters.validate_download_url("https://198.18.0.12/img.png")
        addresses = [(socket.AF_INET, socket.SOCK_STREAM, 0, "", ("198.18.0.12", 443))]
        with patch.object(server.url_request, "getproxies", return_value={}), \
                patch.object(socket, "getaddrinfo", return_value=addresses), \
                patch.object(socket, "create_connection", side_effect=OSError("reached tun")) as connect:
            with self.assertRaises(OSError):
                server.fetch_image("https://cdn.example.com/sprite.png")
            connect.assert_called_once()


class ProtocolAdapterTests(unittest.TestCase):
    def test_relay_serving_claude_or_gemini_stays_openai_in_auto_mode(self):
        self.assertEqual(adapters.detect_chat_protocol("https://relay.example.com/v1", "auto"), "openai")
        self.assertEqual(adapters.detect_chat_protocol("https://api.anthropic.com/v1", "auto"), "anthropic")
        self.assertEqual(adapters.detect_chat_protocol("https://generativelanguage.googleapis.com/v1beta", "auto"), "gemini")

    def test_openai_url_normalization_handles_legacy_siliconflow_and_custom_base(self):
        self.assertEqual(
            adapters.resolve_chat_url("https://api.siliconflow.cn/v1/images/generations", "openai", "m"),
            "https://api.siliconflow.cn/v1/chat/completions",
        )
        self.assertEqual(
            adapters.resolve_chat_url("http://127.0.0.1:3000/v1", "openai", "m"),
            "http://127.0.0.1:3000/v1/chat/completions",
        )
        self.assertEqual(
            adapters.resolve_chat_url("https://proxy.example.com", "openai", "m"),
            "https://proxy.example.com/v1/chat/completions",
        )

    def test_anthropic_chat_request_and_response_round_trip(self):
        messages = [
            {"role": "system", "content": "sys prompt"},
            {"role": "user", "content": [
                {"type": "image_url", "image_url": {"url": "data:image/png;base64,AAAA"}},
                {"type": "text", "text": "describe"},
            ]},
        ]
        url, headers, payload = adapters.build_chat_request(
            protocol="anthropic", base_url="https://api.anthropic.com", api_key="sk-ant",
            model="claude-sonnet-4-5", messages=messages, max_tokens=900,
        )
        self.assertEqual(url, "https://api.anthropic.com/v1/messages")
        self.assertEqual(headers["x-api-key"], "sk-ant")
        self.assertEqual(payload["system"], "sys prompt")
        self.assertEqual(payload["messages"][0]["content"][0]["source"]["data"], "AAAA")
        text = adapters.parse_chat_response("anthropic", {"content": [{"type": "text", "text": '{"ok":true}'}]})
        self.assertEqual(text, '{"ok":true}')

    def test_gemini_chat_and_image_request_and_response_round_trip(self):
        messages = [
            {"role": "system", "content": "json only"},
            {"role": "user", "content": [
                {"type": "image_url", "image_url": {"url": "data:image/png;base64,BBBB"}},
                {"type": "text", "text": "locate"},
            ]},
        ]
        url, headers, payload = adapters.build_chat_request(
            protocol="gemini", base_url="https://generativelanguage.googleapis.com/v1beta",
            api_key="gm-key", model="gemini-2.5-flash", messages=messages, max_tokens=900,
        )
        self.assertEqual(url, "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent")
        self.assertEqual(headers["x-goog-api-key"], "gm-key")
        self.assertEqual(payload["generationConfig"]["responseMimeType"], "application/json")
        self.assertEqual(payload["contents"][0]["parts"][0]["inlineData"]["data"], "BBBB")
        self.assertEqual(
            adapters.parse_chat_response("gemini", {"candidates": [{"content": {"parts": [{"text": '{"a":1}'}]}}]}),
            '{"a":1}',
        )

        img_url, img_headers, img_payload = adapters.build_gemini_drawing_request(
            base_url="https://generativelanguage.googleapis.com/v1beta",
            api_key="gm-key", model="gemini-2.5-flash-image",
            prompt="draw fox", references=["data:image/png;base64,CCCC"],
        )
        self.assertIn("gemini-2.5-flash-image:generateContent", img_url)
        self.assertEqual(img_headers["x-goog-api-key"], "gm-key")
        self.assertEqual(img_payload["generationConfig"]["responseModalities"], ["TEXT", "IMAGE"])
        self.assertEqual(
            adapters.extract_gemini_image({"candidates": [{"content": {"parts": [{"inlineData": {"data": "IMG_B64"}}]}}]}),
            "IMG_B64",
        )

    def test_resolve_role_configs_legacy_and_independent_override(self):
        # Legacy config stays 100% compatible
        legacy = adapters.resolve_role_configs({
            "api_url": "https://api.siliconflow.cn/v1/images/generations",
            "model": "doubao-seedream-5-5-261028",
            "ark_api_key": "ark-123",
            "api_key": "sf-456",
            "review_model": "deepseek-ai/DeepSeek-V4.1-Flash",
        }, ark_models=("doubao-seedream-5-5-261028",))
        self.assertEqual(legacy["drawing"]["protocol"], "ark")
        self.assertEqual(legacy["drawing"]["api_key"], "ark-123")
        self.assertEqual(legacy["planner"]["api_key"], "sf-456")
        self.assertTrue(legacy["coordinator"]["inherited"])
        self.assertEqual(legacy["coordinator"]["model"], "deepseek-ai/DeepSeek-V4.1-Flash")

        # Independent custom endpoints for all 3 roles
        migrated = adapters.resolve_role_configs({
            "model": "custom",
            "drawing_protocol": "openai",
            "drawing_api_url": "http://127.0.0.1:8080/v1",
            "drawing_api_key": "draw-key",
            "drawing_model": "my-sprite-gen",
            "planner_protocol": "anthropic",
            "planner_api_url": "https://api.anthropic.com/v1",
            "planner_api_key": "plan-key",
            "review_model": "claude-sonnet-4-5",
            "coordinator_protocol": "gemini",
            "coordinator_api_url": "https://generativelanguage.googleapis.com/v1beta",
            "coordinator_api_key": "coord-key",
            "coordinator_model": "gemini-2.5-flash",
        })
        self.assertEqual(migrated["drawing"]["model"], "my-sprite-gen")
        self.assertEqual(migrated["drawing"]["api_url"], "http://127.0.0.1:8080/v1")
        self.assertEqual(migrated["planner"]["protocol"], "anthropic")
        self.assertEqual(migrated["coordinator"]["protocol"], "gemini")
        self.assertFalse(migrated["coordinator"]["inherited"])


class ConfigHttpTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        root = patch.object(server, "ROOT", self.root)
        root.start()
        self.addCleanup(root.stop)
        env = patch.dict(os.environ, {key: "" for key in (*server.KEY_ENV.values(), "AI_SERVICE_TOKEN")})
        env.start()
        self.addCleanup(env.stop)
        self.httpd = server.GenerationHTTPServer(("127.0.0.1", 0), server.Handler)
        thread = threading.Thread(target=self.httpd.serve_forever, args=(.02,))
        thread.start()
        self.addCleanup(self.httpd.server_close)
        self.addCleanup(thread.join)
        self.addCleanup(self.httpd.shutdown)

    def request(self, path="/v1/config", body=None, **headers):
        conn = http.client.HTTPConnection("127.0.0.1", self.httpd.server_port, timeout=3)
        try:
            conn.request("POST" if body is not None else "GET", path,
                         json.dumps(body) if body is not None else None,
                         {"Content-Type": "application/json", **headers})
            response = conn.getresponse()
            return response.status, response.read().decode()
        finally:
            conn.close()

    def test_three_role_migration_retention_and_public_status(self):
        secrets = {"drawing_api_key": "DRAW-private", "planner_api_key": "PLAN-private",
                   "coordinator_api_key": "COORD-private"}
        config = dict(model="custom", drawing_model="sprite-v2", drawing_protocol="openai",
                      drawing_api_url="http://127.0.0.1:18080/v1", image_result_path="data.0.png",
                      planner_api_url="https://api.anthropic.com/v1", planner_protocol="anthropic", review_model="claude",
                      coordinator_api_url="https://generativelanguage.googleapis.com/v1beta",
                      coordinator_protocol="gemini", coordinator_model="flash", max_concurrent_jobs=6,
                      fast_local_anchors=True)
        status, text = self.request(body={**config, **secrets})
        self.assertEqual(status, 200, text)
        self.assertTrue(json.loads(text)["restart_required"])
        self.assertFalse(json.loads(self.request(body={k: "" for k in secrets})[1])["restart_required"])
        status, text = self.request()
        self.assertEqual(status, 200)
        public = json.loads(text)
        self.assertEqual({k: public[k] for k in config}, config)
        self.assertTrue(all(public[role + "_key_configured"] for role in server.ROLE_NAMES))
        self.assertTrue(all(value not in text and key not in public for key, value in secrets.items()))
        self.assertEqual({key: server.stored_configuration()[key] for key in secrets}, secrets)
        for path in ("/api/combat/options", "/api/workshop/options"):
            status, text = self.request(path)
            opts = json.loads(text)
            self.assertEqual((status, opts["drawing"], opts["planner"], opts["coordinator"], opts["configured"]),
                             (200, "sprite-v2", "claude", "flash", True))
        health = json.loads(self.request("/health")[1])
        self.assertTrue(health["configured"])
        self.assertEqual(health["max_concurrent_jobs"], server.EXECUTOR._max_workers)
        self.assertFalse((self.root / "config.tmp").exists())

    def test_invalid_updates_and_cross_origin_are_rejected_atomically(self):
        self.assertEqual(self.request(body={"api_key": "legacy"})[0], 200)
        before = server.stored_configuration()
        for update in ({"drawing_api_url": "http://example.com/v1"}, {"planner_protocol": "ark"},
                       {"drawing_protocol": "anthropic"}, {"coordinator_protocol": "other"},
                       {"model": "custom"}, {"fast_local_anchors": "false"},
                       {"planner_api_url": "https://[invalid"}, {"api_url": "http://localhost:bad/v1"},
                       {"coordinator_api_url": "https://example.com/v1?key=private-key"}):
            with self.subTest(update=update):
                status, text = self.request(body=update)
                self.assertEqual(status, 400, text)
                self.assertNotIn("private-key", text)
                self.assertEqual(server.stored_configuration(), before)
        self.assertEqual(self.request(body={}, Origin="https://example.com")[0], 403)
        self.assertEqual(self.request(Host="example.com")[0], 403)
        self.assertEqual(self.request(body={"max_concurrent_jobs": 99})[0], 200)
        self.assertEqual(server.stored_configuration()["max_concurrent_jobs"], 8)

    def test_environment_keys_stay_read_only(self):
        with patch.dict(os.environ, {"PLANNER_API_KEY": "environment-only"}):
            self.assertEqual(self.request(body={"planner_api_key": "replacement"})[0], 200)
            self.assertNotIn("planner_api_key", server.stored_configuration())
            public = self.request()[1]
            self.assertNotIn("environment-only", public)
            self.assertTrue(json.loads(public)["planner_key_configured"])
            self.assertEqual(server.resolved_roles(server.configuration())["planner"]["api_key"], "environment-only")

    def test_origin_changes_require_explicit_replacement_or_clear(self):
        for role in server.ROLE_NAMES:
            with self.subTest(role=role):
                key, url = role + "_api_key", role + "_api_url"
                self.assertEqual(self.request(body={key: "saved", url: "https://first.example/v1"})[0], 200)
                for address in ("https://second.example/v1", "https://first.example:444/v1"):
                    status, error = self.request(body={url: address, key: ""})
                    self.assertEqual(status, 400, error)
                    self.assertEqual(server.stored_configuration()[url], "https://first.example/v1")
                self.assertEqual(self.request(body={url: "https://FIRST.example:443/v2"})[0], 200)
                self.assertEqual(self.request(body={url: "https://second.example/v1", key: "new"})[0], 200)
                self.assertEqual(self.request(body={"clear_" + key: True, url: ""})[0], 200)
                self.assertFalse(server.stored_configuration()[key])

    def test_coordinator_clear_restores_inheritance_and_env_cannot_be_retargeted(self):
        config = dict(planner_api_key="planner", coordinator_api_key="coordinator",
                      coordinator_api_url="https://coord.example/v1", coordinator_model="fast")
        self.assertEqual(self.request(body=config)[0], 200)
        reset = dict(coordinator_protocol="auto", coordinator_api_url="", coordinator_model="")
        self.assertEqual(self.request(body=reset)[0], 400)
        self.assertEqual(self.request(body={**reset, "clear_coordinator_api_key": True})[0], 200)
        public = json.loads(self.request()[1])
        self.assertTrue(public["coordinator_key_configured"])
        self.assertFalse(public["coordinator_key_independent"])
        self.assertEqual(server.resolved_roles(server.configuration())["coordinator"]["api_key"], "planner")
        with patch.dict(os.environ, {"PLANNER_API_KEY": "env-only"}):
            for body in ({"planner_protocol": "gemini", "planner_api_key": "ignored"},
                         {"clear_planner_api_key": True}):
                self.assertEqual(self.request(body=body)[0], 400)

    def test_null_config_health_and_page_headers(self):
        fields = (*server.PUBLIC_CONFIG_FIELDS, *server.KEY_ENV, "service_token")
        (self.root / "config.json").write_text(json.dumps(dict.fromkeys(fields)), encoding="utf-8")
        self.assertEqual(json.loads(self.request("/health")[1])["model"], server.DEFAULT_MODEL)
        self.assertEqual(self.request(body={"model": "custom", "drawing_model": "my-atlas"})[0], 200)
        self.assertEqual(json.loads(self.request("/health")[1])["model"], "my-atlas")
        conn = http.client.HTTPConnection("127.0.0.1", self.httpd.server_port, timeout=3)
        try:
            conn.request("GET", "/")
            reply = conn.getresponse()
            self.assertEqual(reply.getheader("X-Content-Type-Options"), "nosniff")
            self.assertEqual(reply.getheader("Cache-Control"), "no-store")
        finally:
            conn.close()

    def test_both_demo_routes_run_offline_with_custom_live_drawing(self):
        origin = f"http://127.0.0.1:{self.httpd.server_port}"
        live = {"drawing_protocol": "libtv", "drawing_model": server.KOLORS_MODEL,
                "drawing_api_url": "https://gateway.example/v1"}
        self.assertEqual(self.request(body=live)[0], 200)
        with patch.object(server, "WORKSHOP_DIR", self.root / "workshop"), patch.object(server, "JOBS", {}), \
                patch.object(server, "draw_libtv") as cli, patch.object(server.urllib.request, "urlopen") as upstream:
            for path, mode in (("combat", "demo"), ("workshop", "workshop_demo")):
                submit = server.enqueue_workshop if path == "workshop" else server.enqueue_combat
                with patch.object(server, submit.__name__, wraps=submit) as enqueue:
                    status, reply = self.request(f"/api/{path}/runs", {"mode": mode, "description": "月猫"}, Origin=origin)
                self.assertEqual(status, 202, reply)
                settings = enqueue.call_args.args[2 if path == "workshop" else 1]
                self.assertEqual([settings[k] for k in ("model", "drawing_model", "drawing_protocol", "drawing_api_url")],
                                 [server.ARK_MODEL, "", "auto", ""])
                prefix = "/v1/workshop/jobs/" if path == "workshop" else "/v1/jobs/"
                deadline = time.monotonic() + 10
                while True:
                    job = json.loads(self.request(prefix + json.loads(reply)["job_id"])[1])
                    if job["status"] not in ("running", "queued") or time.monotonic() >= deadline:
                        break
                    time.sleep(.02)
                self.assertEqual(job["status"], "ready", job.get("error"))
            cli.assert_not_called()
            upstream.assert_not_called()
        self.assertEqual(server.configuration()["drawing_protocol"], "libtv")

    def test_legacy_ark_and_settings_page(self):
        status, text = self.request(body={"model": server.ARK_FLASH_MODEL, "api_key": "old-plan", "ark_api_key": "old-art"})
        self.assertEqual(status, 200, text)
        roles = server.resolved_roles(server.configuration())
        self.assertEqual((roles["drawing"]["api_url"], roles["drawing"]["api_key"]), (server.ARK_API, "old-art"))
        self.assertEqual(roles["planner"]["api_key"], "old-plan")
        self.assertTrue(roles["coordinator"]["inherited"])
        status, page = self.request("/")
        self.assertEqual(status, 200)
        self.assertEqual(page.count("<section>"), 3)
        for model in server.GAME_MODELS:
            self.assertIn(f'value="{model}"', page)
        for role in server.ROLE_NAMES:
            self.assertIn(f'id="{role}_api_key" type="password"', page)
        self.assertNotIn("old-art", self.request()[1])

    def test_legacy_openai_and_model_override_with_query_gateway(self):
        status, _ = self.request(body={"model": server.OPENAI_MODEL, "openai_api_key": "old-openai"})
        self.assertEqual(status, 200)
        settings = server.configuration()
        self.assertEqual(server.drawing_endpoint(settings), server.OPENAI_API + "/images/edits")
        self.assertEqual(server.drawing_endpoint(settings, has_references=False), server.OPENAI_API + "/images/generations")
        self.assertEqual(server.resolved_roles(settings)["planner"]["model"], server.OPENAI_VISION_MODEL)
        status, _ = self.request(body={"model": server.DEFAULT_MODEL, "drawing_model": "gateway-model",
                                        "drawing_api_key": "draw-new", "drawing_api_url": "https://relay.example/v1?version=2"})
        self.assertEqual(status, 200)
        settings = server.configuration()
        self.assertEqual(server.drawing_endpoint(settings), "https://relay.example/v1/images/generations?version=2")
        self.assertEqual(server.resolved_roles(settings)["drawing"]["model"], "gateway-model")


def json_response(value):
    stream = io.BytesIO(json.dumps(value).encode())
    stream.status = 200
    stream.headers = Message()
    stream.headers["Content-Type"] = "application/json"
    return stream


class RoutingTests(unittest.TestCase):
    def test_role_keys_are_scoped_to_origin(self):
        legacy = dict(api_key="legacy", openai_api_key="official", ark_api_key="ark",
                      model=server.ARK_FLASH_MODEL)
        url = "http://192.168.1.50:11434/v1"
        roles = server.resolved_roles({**legacy, "drawing_api_url": url, "planner_api_url": url,
                                       "coordinator_api_url": url})
        self.assertTrue(all(not r["api_key"] for r in roles.values()))
        self.assertEqual(roles["drawing"]["protocol"], "openai")
        self.assertFalse(server.resolved_roles({**legacy, "coordinator_api_url": url})["coordinator"]["api_key"])
        for proto, expected_url in (("anthropic", "https://api.anthropic.com/v1"),
                                    ("gemini", "https://generativelanguage.googleapis.com/v1beta")):
            with self.subTest(proto=proto):
                coord = server.resolved_roles({**legacy, "coordinator_protocol": proto})["coordinator"]
                self.assertEqual((coord["api_url"], coord["api_key"]), (expected_url, ""))
        planner = server.resolved_roles({**legacy, "planner_protocol": "openai", "planner_api_key": "new"})["planner"]
        self.assertEqual((planner["api_url"], planner["api_key"]), (server.OPENAI_API, "new"))
        coord = server.resolved_roles({**legacy, "coordinator_api_url": "https://API.SILICONFLOW.CN:443/v2"})["coordinator"]
        self.assertEqual(coord["api_key"], "legacy")

    def test_provider_redirect_refused_before_second_request(self):
        paths = []
        deliveries = []

        class Destination(BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def do_GET(self):
                deliveries.append(self.path)
                self.send_response(204)
                self.end_headers()

            do_POST = do_GET

        class Redirect(BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def do_POST(self):
                self.rfile.read(int(self.headers["Content-Length"]))
                paths.append(self.path)
                self.send_response(302)
                self.send_header("Location", f"http://127.0.0.1:{target.server_port}/fixture.png")
                self.end_headers()

        with ThreadingHTTPServer(("127.0.0.1", 0), Destination) as target, ThreadingHTTPServer(("127.0.0.1", 0), Redirect) as gateway:
            threads = [threading.Thread(target=httpd.serve_forever, args=(.02,)) for httpd in (target, gateway)]
            for thread in threads:
                thread.start()
            origin = f"http://127.0.0.1:{gateway.server_port}"
            try:
                with self.assertRaisesRegex(server.ServiceError, "不受支持的重定向"):
                    server.request_drawing({"drawing_api_url": origin}, origin + "/v1/images/generations", {"model": "draw"})
                with self.assertRaisesRegex(server.ServiceError, "不受支持的重定向"):
                    server.request_vision(origin + "/messages", {}, {}, "视觉")
                self.assertEqual(paths, ["/v1/images/generations", "/messages"])
                self.assertEqual(deliveries, [])
            finally:
                gateway.shutdown()
                target.shutdown()
                for thread in threads:
                    thread.join()

    def test_provider_transport_checks_resolved_origin_before_sending(self):
        original = "https://provider.example/v1"
        changed = "https://provider.example:8443/v1"
        with patch.object(server.urllib.request, "urlopen") as send:
            with self.assertRaisesRegex(server.ServiceError, "不同源"):
                server.request_drawing({"drawing_api_url": original, "drawing_api_key": "fixture"}, changed, {})
            with self.assertRaisesRegex(server.ServiceError, "不同源"):
                server.request_vision(changed, {}, {"api_url": original, "api_key": "fixture"}, "视觉")
            send.assert_not_called()

    def test_explicit_protocol_selects_reference_format(self):
        refs = ["one", "two"]
        self.assertEqual(server.drawing_payload("relay", "p", refs, protocol="siliconflow"),
                         {"model": "relay", "prompt": "p", "image": "one", "image2": "two"})
        relay = server.drawing_payload(server.ARK_MODEL, "p", refs, protocol="openai", api_url="https://relay.example")
        self.assertEqual(relay["images"], [{"image_url": r} for r in refs])
        self.assertNotIn("size", relay)
        official = server.drawing_payload("custom-image", "p", protocol="openai", api_url=server.OPENAI_API)
        self.assertEqual([official[k] for k in ("size", "background", "output_format", "quality")],
                         [server.OPENAI_IMAGE_SIZE, "transparent", "png", "high"])
        raw = combat_trace.demo_sheet()
        settings = dict(model="custom", drawing_model="ep-20260401-demo", drawing_protocol="ark", drawing_api_key="local")
        with tempfile.TemporaryDirectory() as tmp, patch.object(server.urllib.request, "urlopen",
                return_value=json_response({"b64_json": base64.b64encode(raw).decode()})) as send:
            trace = combat_trace.Trace(Path(tmp), "示例", "game")
            self.assertEqual(server.draw_game_sheet(settings, "画图", raw, trace, "绘图"), raw)
        body = json.loads(send.call_args.args[0].data)
        self.assertNotIn("images", body)
        self.assertTrue(body["image"].startswith("data:image/png;base64,"))
        self.assertEqual([body[k] for k in ("model", "size", "output_format", "response_format", "watermark")],
                         ["ep-20260401-demo", "1536x1280", "png", "url", False])

    def test_compact_settings_preserve_payload_model(self):
        raw = combat_trace.demo_sheet()
        reply = {"data": [{"b64_json": base64.b64encode(raw).decode()}]}
        payload = {"model": "payload-model", "prompt": "画图"}
        for settings, url, key in (({}, server.DEFAULT_URL, ""),
                                   ({"api_key": "legacy"}, "https://relay.example/v1/images/generations", ""),
                                   ({"drawing_api_key": "draw"}, "https://relay.example/v1/images/generations", "draw")):
            with self.subTest(settings=settings), patch.object(server.urllib.request, "urlopen",
                                                               return_value=json_response(reply)) as send:
                self.assertEqual(server.request_drawing(settings, url, payload), raw)
                request = send.call_args.args[0]
                self.assertEqual(json.loads(request.data)["model"], "payload-model")
                self.assertEqual(request.get_header("Authorization"), "Bearer " + key)

    def test_protocol_domains_and_siliconflow_only_options(self):
        for host in ("volces.com.example", "mysiliconflow.cn", "siliconflow.example"):
            self.assertEqual(adapters.detect_drawing_protocol("https://" + host, server.ARK_MODEL,
                             ark_models=server.ARK_MODELS), "openai")
        for url, expected in ((server.DEFAULT_URL, True), ("https://relay.example", False)):
            _, _, body = adapters.build_chat_request(protocol="openai", base_url=url, model=server.DEFAULT_REVIEW_MODEL,
                                                     api_key="", messages=[])
            self.assertEqual("enable_thinking" in body, expected)

    def test_gemini_skips_thoughts_and_null_content(self):
        response = {"candidates": [{"content": None}, {"content": {"parts": [
            {"thought": True, "text": "draft", "inlineData": {"data": "intermediate"}},
            {"text": "final", "inlineData": {"data": "final-image"}}]}}]}
        self.assertEqual(adapters.parse_chat_response("gemini", response), "final")
        self.assertEqual(adapters.extract_gemini_image(response), "final-image")
        with self.assertRaises(adapters.AdapterError):
            adapters.parse_chat_response("gemini", {"candidates": [{"content": None}]})
        self.assertIsNone(adapters.extract_gemini_image({"candidates": [{"content": None}]}))

    def test_coordinator_model_override_on_inherited_full_gemini_url(self):
        settings = dict(planner_api_url="https://gateway.example/v1beta/models/large:generateContent",
                        planner_api_key="planner", review_model="large", coordinator_model="fast")
        roles = server.resolved_roles(settings)
        self.assertEqual(roles["coordinator"]["protocol"], "gemini")
        for role in ("planner", "coordinator"):
            config = roles[role]
            url = adapters.resolve_chat_url(config["api_url"], config["protocol"], config["model"])
            model = "large" if role == "planner" else "fast"
            self.assertEqual(url, f"https://gateway.example/v1beta/models/{model}:generateContent")

    def test_alternating_gemini_coordinator_and_anthropic_planner(self):
        settings = dict(model="custom", drawing_api_key="draw-private", planner_api_key="plan-private",
                        planner_api_url="https://planner.example/v1", planner_protocol="anthropic", review_model="claude",
                        coordinator_api_key="coord-private", coordinator_api_url="https://coord.example/v1beta",
                        coordinator_protocol="gemini", coordinator_model="flash")
        messages = [{"role": "user", "content": "生成"}]
        replies = [json_response({"candidates": [{"content": {"parts": [{"text": "契约"}]}}]}),
                   json_response({"content": [{"type": "text", "text": "蓝图"}]})]
        with tempfile.TemporaryDirectory() as tmp, patch.object(server.urllib.request, "urlopen", side_effect=replies) as send:
            trace = combat_trace.Trace(Path(tmp), "角色", "game")
            self.assertEqual(server.ask_vision_model(settings, messages, trace, "协调", worker="coordinator"), "契约")
            self.assertEqual(server.ask_vision_model(settings, messages, trace, "设计", worker="blueprint"), "蓝图")
            first, second = [call.args[0] for call in send.call_args_list]
            self.assertEqual(first.full_url, "https://coord.example/v1beta/models/flash:generateContent")
            self.assertEqual(second.full_url, "https://planner.example/v1/messages")
            first_headers, second_headers = [dict((k.lower(), v) for k, v in req.header_items()) for req in (first, second)]
            self.assertEqual(first_headers["x-goog-api-key"], "coord-private")
            self.assertEqual(second_headers["x-api-key"], "plan-private")
            self.assertNotIn("x-goog-api-key", second_headers)
            self.assertNotIn("x-api-key", first_headers)
            self.assertFalse(any("authorization" in h for h in (first_headers, second_headers)))
            self.assertEqual(json.loads(second.data)["model"], "claude")
            self.assertNotIn("-private", (Path(tmp) / "trace.json").read_text(encoding="utf-8"))

    def test_gemini_drawing_uses_native_image_output(self):
        raw = combat_trace.demo_sheet()
        encoded = base64.b64encode(raw).decode()
        settings = dict(model="custom", drawing_model="gemini-image", drawing_protocol="gemini", drawing_api_key="gm-private")
        response = json_response({"candidates": [{"content": {"parts": [{"inlineData": {"mimeType": "image/png", "data": encoded}}]}}]})
        with tempfile.TemporaryDirectory() as tmp, patch.object(server.urllib.request, "urlopen", return_value=response) as send:
            trace = combat_trace.Trace(Path(tmp), "角色", "game")
            self.assertEqual(server.draw_game_sheet(settings, "画图", raw, trace, "绘图"), raw)
        request = send.call_args.args[0]
        self.assertTrue(request.full_url.endswith("/models/gemini-image:generateContent"))
        self.assertIn(("x-goog-api-key", "gm-private"), [(k.lower(), v) for k, v in request.header_items()])
        body = json.loads(request.data)
        self.assertEqual(body["generationConfig"]["responseModalities"], ["TEXT", "IMAGE"])
        parts = body["contents"][0]["parts"]
        self.assertTrue(parts[0]["inlineData"]["data"])
        self.assertEqual(parts[-1]["text"], "画图")

    def test_local_gateway_download_is_bound_to_origin_including_redirects(self):
        raw = combat_trace.demo_sheet()
        paths = []
        class Gateway(BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def do_POST(self):
                self.rfile.read(int(self.headers["Content-Length"]))
                self.send_response(200)
                self.end_headers()
                self.wfile.write(json.dumps({"result": {"image": origin.upper() + "/start"}}).encode())

            def do_GET(self):
                paths.append(self.path)
                if self.path == "/start":
                    self.send_response(302)
                    self.send_header("Location", self.server.image_url)
                    self.end_headers()
                else:
                    self.send_response(200)
                    self.end_headers()
                    self.wfile.write(raw)

        with ThreadingHTTPServer(("127.0.0.1", 0), Gateway) as gateway:
            origin = f"http://127.0.0.1:{gateway.server_port}"
            gateway.image_url = origin + "/img.png"
            thread = threading.Thread(target=gateway.serve_forever, args=(.02,))
            thread.start()
            try:
                settings = dict(model="custom", drawing_model="sprite", drawing_api_url=origin + "/v1",
                                drawing_api_key="local-private", image_result_path="result.image")
                url = server.drawing_endpoint(settings)
                body = server.drawing_payload("sprite", "画图")
                self.assertEqual(server.request_drawing(settings, url, body), raw)
                self.assertEqual(paths, ["/start", "/img.png"])
                self.assertEqual(server.fetch_image(gateway.image_url, allowed_local_hosts=(origin.upper(),)), raw)
                gateway.image_url = "http://127.0.0.1:9999/secret.png"
                with self.assertRaises(server.ServiceError):
                    server.request_drawing(settings, url, body)
                with self.assertRaises(server.ServiceError):
                    server.fetch_image(gateway.image_url, allowed_local_hosts=(origin,))
            finally:
                gateway.shutdown()
                thread.join()

    def test_coordinator_openai_with_blank_url_does_not_leak_key_to_non_openai_planner(self):
        for planner_cfg in (
            {"api_key": "sf-key"},
            {"planner_protocol": "anthropic", "planner_api_key": "ant-key"},
            {"planner_protocol": "gemini", "planner_api_key": "gm-key"},
        ):
            roles = adapters.resolve_role_configs({
                **planner_cfg,
                "coordinator_protocol": "openai",
                "coordinator_api_key": "oa-coord-key",
                "coordinator_model": "gpt-5.4-mini",
            })
            self.assertEqual(roles["coordinator"]["api_url"], adapters.DEFAULT_OPENAI_BASE_URL)
            self.assertEqual(roles["coordinator"]["api_key"], "oa-coord-key")

    def test_provider_request_sets_user_agent_and_vision_403_surfaces_redacted_detail(self):
        req = server._provider_request(
            "https://api.example.com/v1/chat/completions", {"model": "m"},
            {"Authorization": "Bearer secret-key", "Content-Type": "application/json"},
            configured_url="https://api.example.com/v1/chat/completions",
        )
        headers = {k.lower(): v for k, v in req.header_items()}
        self.assertIn("mozilla/5.0", headers["user-agent"].lower())
        self.assertEqual(headers["accept"], "application/json")

        err = server.url_error.HTTPError(
            "https://api.example.com/v1/chat/completions", 403, "Forbidden", {},
            io.BytesIO(json.dumps({"error": {"code": "model_denied", "message": "key secret-key cannot use gpt-6.2-sol"}}).encode()),
        )
        with patch.object(server.urllib.request, "urlopen", side_effect=err):
            with self.assertRaises(server.ServiceError) as raised:
                server.request_vision(
                    "https://api.example.com/v1/chat/completions", {"model": "gpt-6.2-sol"},
                    {"api_url": "https://api.example.com/v1/chat/completions", "api_key": "secret-key"},
                    "测试",
                )
        self.assertIn("HTTP 403", str(raised.exception))
        self.assertIn("gpt-6.2-sol", str(raised.exception))
        self.assertNotIn("secret-key", str(raised.exception))
        self.assertEqual(raised.exception.diagnostics["provider_code"], "model_denied")


if __name__ == "__main__":
    unittest.main()
