"""Package a public server preset with a pinned, already released player EXE."""
from pathlib import Path
import argparse, hashlib, json, zipfile


def digest(data):
    return hashlib.sha256(data).hexdigest()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--source', type=Path, required=True)
    parser.add_argument('--profile', type=Path, required=True)
    parser.add_argument('--out', type=Path, required=True)
    args = parser.parse_args()
    profile_path = args.profile.resolve()
    profile = json.loads(profile_path.read_text('utf-8'))
    assert digest(args.source.read_bytes()) == profile['sourceSha256'], 'Source release hash mismatch'
    assert Path(profile['outputName']).name == profile['outputName']
    with zipfile.ZipFile(args.source) as source:
        assert source.testzip() is None, 'Source ZIP corrupt'
        assert set(source.namelist()) == {'DOFLauncher.exe', 'launcher.settings.example.json', '使用说明.md'}
        files = {name: source.read(name) for name in source.namelist()}
    # Git keeps public text as LF; reproduce the Windows-delivered file bytes.
    def windows_text(path):
        return path.read_bytes().replace(b'\r\n', b'\n').replace(b'\n', b'\r\n')
    files['launcher.settings.json'] = windows_text(profile_path.parent / 'launcher-settings.public.json')
    files['本服使用说明.md'] = windows_text(profile_path.parent / 'README.md')
    settings = json.loads(files['launcher.settings.json'])
    assert settings['serverHost'] == '' and settings['installDirectory'] == '.'
    assert settings['manifestUrl'] == '' and settings['updatePublicKeyPem'] == ''
    assert settings['serverPreset']['port'] == 18443
    for key in ['certificateSha256', 'pvfSha256']:
        value = settings['serverPreset'][key]
        assert len(value) == 64 and all(c in '0123456789abcdefABCDEF' for c in value)
    assert set(files) == set(profile['memberSha256'])
    for name, data in files.items():
        assert digest(data) == profile['memberSha256'][name], 'Member differs from locally delivered package: ' + name
    args.out.mkdir(parents=True, exist_ok=True)
    output = args.out / profile['outputName']
    assert not output.exists(), 'Never overwrite a frozen package'
    with zipfile.ZipFile(output, 'w', zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for name in sorted(files):
            entry = zipfile.ZipInfo(name, date_time=(2026, 12, 25, 0, 0, 0))
            entry.compress_type = zipfile.ZIP_DEFLATED
            entry.external_attr = 0o100644 << 16
            archive.writestr(entry, files[name], compresslevel=6)
    with zipfile.ZipFile(output) as archive:
        assert archive.testzip() is None
        for name, expected in profile['memberSha256'].items():
            assert digest(archive.read(name)) == expected
    sha = digest(output.read_bytes())
    (args.out / 'SHA256SUMS-CSharp100.txt').write_text(sha + '  ' + output.name + '\n', 'utf-8')
    report = dict(passed=True, archive=output.name, sha256=sha, bytes=output.stat().st_size,
                  members=profile['memberSha256'], sourceSha256=profile['sourceSha256'],
                  matchesLocalPackageMembers=True, credentialsOrPrivateKeysIncluded=False,
                  graphicalGameplayVerified=False)
    (args.out / 'configured-package-verification.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), 'utf-8')
    print(json.dumps(report, ensure_ascii=False))


if __name__ == '__main__':
    main()
