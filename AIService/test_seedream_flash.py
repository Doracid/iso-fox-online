import base64
from email.message import Message
import io
import json
import unittest
from unittest.mock import patch
from PIL import Image
import combat_trace
import fox_sheet
import server


class SeedreamFlashTests(unittest.TestCase):
    def test_flash_uses_ark_credentials_and_endpoint(self):
        settings = {'model': server.ARK_FLASH_MODEL, 'ark_api_key': 'ark-test', 'api_key': 'other-test'}
        self.assertEqual(server.drawing_key(settings), 'ark-test')
        self.assertEqual(server.drawing_endpoint(settings), server.ARK_API)
        self.assertFalse(server.drawing_configured({**settings, 'ark_api_key': ''}))
        with self.assertRaises(server.ServiceError):
            server.drawing_endpoint({**settings, 'ark_api_key': ''})

    def test_flash_accepts_layout_references_without_native_alpha_requirement(self):
        payload = server.drawing_payload(server.ARK_FLASH_MODEL, '透明玻璃茶壶，背景透明，四周透明分隔', ['a', 'b'])
        self.assertEqual(payload['background'], 'opaque')
        self.assertEqual(payload['image'], ['a', 'b'])
        self.assertEqual(payload['output_format'], 'png')
        self.assertEqual(payload['size'], '1536x1280')
        self.assertIn('透明玻璃茶壶', payload['prompt'])
        self.assertIn('#FFFFFF', payload['prompt'])
        self.assertNotIn('背景透明', payload['prompt'])
        self.assertNotIn('四周透明分隔', payload['prompt'])
        self.assertNotIn('quality', payload)
        self.assertNotIn('seed', payload)

    def test_pro_uses_ark_route_and_safe_background(self):
        settings = {'model': server.ARK_PRO_MODEL, 'ark_api_key': 'ark-test'}
        self.assertEqual(server.drawing_endpoint(settings), server.ARK_API)
        payload = server.drawing_payload(server.ARK_PRO_MODEL, '透明玻璃，背景透明', ['reference'])
        self.assertEqual(payload['model'], 'doubao-seedream-5-0-pro-260628')
        self.assertEqual(payload['background'], 'opaque')
        self.assertEqual(payload['image'], 'reference')
        self.assertIn('透明玻璃', payload['prompt'])
        self.assertIn(server.ARK_PRO_MODEL, server.SETUP_HTML)

    def test_flash_text_to_image_does_not_send_invalid_transparency(self):
        payload = server.drawing_payload(server.ARK_FLASH_MODEL, '蓝色小机器人')
        self.assertNotIn('image', payload)
        self.assertEqual(payload['background'], 'opaque')

    def test_seedream_55_retains_native_transparency(self):
        payload = server.drawing_payload(server.ARK_MODEL, '透明背景', ['reference'])
        self.assertEqual(payload['background'], 'transparent')
        self.assertEqual(payload['prompt'], '透明背景')
        self.assertEqual(payload['image'], 'reference')

    def test_flash_response_ignores_siliconflow_custom_result_path(self):
        output = io.BytesIO()
        Image.new('RGB', (32, 32), 'white').save(output, 'PNG')
        raw = output.getvalue()
        response = io.BytesIO(json.dumps({'data': [{'b64_json': base64.b64encode(raw).decode()}]}).encode())
        response.headers = Message()
        response.headers['Content-Type'] = 'application/json'
        response.status = 200
        settings = {'model': server.ARK_FLASH_MODEL, 'ark_api_key': 'ark-test', 'image_result_path': 'obsolete.path'}
        with patch.object(server.urllib.request, 'urlopen', return_value=response) as request:
            result = server.request_drawing(settings, server.ARK_API, server.drawing_payload(server.ARK_FLASH_MODEL, 'test'))
        self.assertEqual(result, raw)
        self.assertEqual(request.call_count, 1)
        body = json.loads(request.call_args.args[0].data)
        self.assertEqual(body['model'], server.ARK_FLASH_MODEL)

    def test_opaque_movement_sheet_becomes_valid_transparent_game_atlas(self):
        raw = combat_trace.demo_sheet()
        image = Image.open(io.BytesIO(raw)).convert('RGBA')
        white = Image.new('RGB', image.size, 'white')
        white.paste(image, mask=image.getchannel('A'))
        output = io.BytesIO()
        white.save(output, 'PNG')
        png = fox_sheet.normalize_sheet(output.getvalue(), fit_canvas=True)
        atlas = Image.open(io.BytesIO(png)).convert('RGBA')
        server.validate_atlas(atlas)
        self.assertEqual(atlas.size, (312, 260))
        self.assertEqual(atlas.getchannel('A').getextrema(), (0, 255))

    def test_flash_visible_in_both_settings_catalogs(self):
        self.assertIn(server.ARK_FLASH_MODEL, server.GAME_MODELS)
        self.assertIn('value="' + server.ARK_FLASH_MODEL + '"', server.SETUP_HTML)
        self.assertFalse(server.IMAGE_MODELS[server.ARK_FLASH_MODEL]['supports_seed'])


if __name__ == '__main__':
    unittest.main()
