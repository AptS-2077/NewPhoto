import argparse
import hashlib
import importlib.util
import json
import os
import pathlib
import urllib.error
import urllib.parse
import urllib.request

specification = importlib.util.spec_from_file_location('release_package', pathlib.Path(__file__).with_name('package-release.py'))
package = importlib.util.module_from_spec(specification)
specification.loader.exec_module(package)


def request(method, url, token, payload=None, binary=False, allow_missing=False):
    if urllib.parse.urlsplit(url).hostname not in {'api.github.com', 'uploads.github.com'}:
        raise ValueError('Unexpected GitHub API host')
    headers = {'Authorization': 'Bearer ' + token, 'Accept': 'application/vnd.github+json', 'X-GitHub-Api-Version': '2022-11-28', 'User-Agent': 'NewPhoto-platform-release'}
    body = None
    if payload is not None:
        body = payload if binary else json.dumps(payload, ensure_ascii=False).encode()
        headers['Content-Type'] = 'application/octet-stream' if binary else 'application/json'
    opener = urllib.request.build_opener(NoRedirect())
    try:
        with opener.open(urllib.request.Request(url, data=body, headers=headers, method=method), timeout=180) as response:
            return json.load(response)
    except urllib.error.HTTPError as error:
        if allow_missing and error.code == 404:
            return None
        raise RuntimeError('GitHub API returned HTTP ' + str(error.code) + ' for ' + method) from None


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, request, response, code, message, headers, new_url):
        return None


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--directory', type=pathlib.Path, required=True)
    arguments = parser.parse_args()
    token = os.environ['GITHUB_TOKEN']
    repository = os.environ['GITHUB_REPOSITORY']
    tag = os.environ['RELEASE_TAG']
    source_sha = os.environ['SOURCE_SHA']
    if repository != 'AptS-2077/NewPhoto':
        raise ValueError('Unexpected publication repository')
    archives = []
    targets = package.release_targets()
    for target, (platform, extension) in targets.items():
        archive = arguments.directory / ('newphoto-' + tag.removeprefix('v') + '-' + platform + extension)
        package.verify_archive(archive, target, tag, source_sha)
        archives.append(archive)
    if {path.name for path in arguments.directory.iterdir()} != {path.name for path in archives}:
        raise ValueError('Unexpected release artifact')
    checksums = ''.join(hashlib.sha256(path.read_bytes()).hexdigest() + '  ' + path.name + '\n' for path in sorted(archives))
    checksum_path = arguments.directory / 'SHA256SUMS'
    checksum_path.write_text(checksums, encoding='utf8', newline='\n')
    archives.append(checksum_path)
    base = 'https://api.github.com/repos/' + repository
    reference = request('GET', base + '/git/ref/tags/' + urllib.parse.quote(tag, safe=''), token)
    if reference['object']['sha'] != source_sha:
        raise ValueError('Source tag moved during build')
    release = request('GET', base + '/releases/tags/' + urllib.parse.quote(tag, safe=''), token, allow_missing=True)
    platforms = 'Windows x64、Linux x64 和 Linux ARM64'
    if 'aarch64-apple-darwin' in targets:
        platforms += '，以及 macOS Intel 和 Apple Silicon'
    notes = (f'NewPhoto {tag} 提供 {platforms} 预编译包。\n\n'
             '每个包均含服务程序、已编译网页、配置模板和启动说明。请自行准备 PostgreSQL、主密钥和上游模型配置。\n\n'
             'Linux x64 需要 glibc 2.35+，Linux ARM64 需要 glibc 2.39+。Windows 程序尚未签名。\n\n'
             '下载后请先核对 `SHA256SUMS`，再阅读包内 `README.md`。\n\n'
             f'源码提交 `{source_sha}`。')
    changelog = pathlib.Path('docs/releases') / (tag + '.md')
    if changelog.is_file():
        notes = changelog.read_text(encoding='utf8').strip() + '\n\n## 下载与安装\n\n' + notes
    if release is None:
        release = request('POST', base + '/releases', token, {'tag_name': tag, 'target_commitish': source_sha, 'name': 'NewPhoto ' + tag, 'body': notes, 'draft': True, 'prerelease': True})
    if not release['draft']:
        raise ValueError('Release already published; refusing to replace assets')
    upload = release['upload_url'].split('{', 1)[0]
    for archive in archives:
        digest = 'sha256:' + hashlib.sha256(archive.read_bytes()).hexdigest()
        existing = next((asset for asset in release['assets'] if asset['name'] == archive.name), None)
        if existing:
            if existing.get('digest') != digest or existing['size'] != archive.stat().st_size:
                raise ValueError('Existing draft asset differs: ' + archive.name)
            continue
        asset = request('POST', upload + '?' + urllib.parse.urlencode({'name': archive.name}), token, archive.read_bytes(), binary=True)
        if asset['state'] != 'uploaded' or asset['size'] != archive.stat().st_size or asset.get('digest') != digest:
            raise ValueError('Uploaded asset verification failed: ' + archive.name)
    release = request('GET', base + '/releases/' + str(release['id']), token)
    if {asset['name'] for asset in release['assets']} != {archive.name for archive in archives}:
        raise ValueError('Release asset list mismatch')
    release = request('PATCH', base + '/releases/' + str(release['id']), token, {'draft': False, 'prerelease': True, 'body': notes})
    print('Published ' + release['html_url'])


if __name__ == '__main__':
    main()
