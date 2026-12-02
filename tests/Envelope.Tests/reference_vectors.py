import ast
import base64
import hashlib
import hmac
import json
from pathlib import Path
import sys

# Run only the offline crypto and envelope nodes from the attached reference.
CONSTANTS = {'AAD', 'MAX_ENVELOPE', 'ERRORS', '_SBOX'}
FUNCTIONS = {
    'EnvelopeError', '_rotl8', '_build_sbox', '_xtime', '_gmul', '_expand_key_aes256',
    '_encrypt_block', '_gf128_mul', '_pad16', '_ctr_xor', '_ghash', '_pure_gcm_seal',
    '_pure_gcm_open', 'gcm_open', 'derive_key', '_b64_strict', 'split_envelope', 'open_envelope',
}
TOKEN = 'demo-reference-only-雪'
TEXT = '离线测试 🧪\n第二行\r\n尾行 '
NONCE = bytes.fromhex('00112233445566778899aabb')


def load_reference(path):
    tree = ast.parse(path.read_text(encoding='utf-8-sig'), filename=str(path))
    tree.body = [node for node in tree.body if
                 isinstance(node, (ast.FunctionDef, ast.ClassDef)) and node.name in FUNCTIONS
                 or isinstance(node, ast.Assign) and len(node.targets) == 1
                 and isinstance(node.targets[0], ast.Name) and node.targets[0].id in CONSTANTS]
    module = {'base64': base64, 'hashlib': hashlib, 'hmac': hmac, '_has_pycrypto': lambda: False}
    exec(compile(tree, str(path), 'exec'), module)
    return module


mode, path, exchange = sys.argv[1:4]
reference = load_reference(Path(path))
exchange = Path(exchange)
if mode == 'produce':
    key = reference['derive_key'](TOKEN)
    ciphertext, tag = reference['_pure_gcm_seal'](key, NONCE, TEXT.encode('utf-8'), reference['AAD'])
    value = base64.b64encode(b''.join(map(base64.b64encode, (NONCE, tag, ciphertext)))).decode('ascii')
    exchange.write_text(json.dumps({'token': TOKEN, 'text': TEXT, 'nonce': NONCE.hex(), 'wire': value,
                                    'key': key.hex()}), encoding='utf-8')
elif mode == 'verify':
    value = exchange.read_text(encoding='utf-8')
    assert reference['open_envelope'](value, TOKEN)[1] == TEXT.encode('utf-8')
    print('PASS: Python opened the independently randomized C# envelope.')
else:
    raise ValueError(mode)
