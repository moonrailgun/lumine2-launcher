#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "${BASH_SOURCE[0]}")"

fail() { printf '发布未完成：%s\n' "$*" >&2; exit 1; }

# Match the three numeric assembly-version fields accepted by build.ps1.
valid_version() {
    local field='(0|[1-9][0-9]{0,4})'
    [[ $1 =~ ^$field\.$field\.$field$ ]] &&
        (( BASH_REMATCH[1] <= 65534 && BASH_REMATCH[2] <= 65534 && BASH_REMATCH[3] <= 65534 ))
}

build_version=$(awk -F "'" '/\[string\]\$Version[[:space:]]*=/ { print $(NF-1); exit }' build.ps1)
valid_version "$build_version" || fail '无法读取 build.ps1 中的默认版本。'
current=$build_version
source='构建默认值，尚无发布标签'
has_origin=false
has_tags=false
tags=''
if prefix=$(git rev-parse --show-prefix 2>/dev/null) && [[ -z $prefix ]]; then
    if git remote get-url origin >/dev/null 2>&1; then
        has_origin=true
        tags=$(git ls-remote --refs --tags --sort=-version:refname origin 'v*') ||
            fail '无法读取 origin 的版本标签，请检查网络和 Git 权限。'
        source='origin 尚无发布标签，使用构建默认值'
    else
        tags=$(git tag --sort=-version:refname --list 'v*')
    fi
fi
while IFS= read -r entry; do
    tag=${entry##*refs/tags/}
    if [[ $tag == v* ]] && valid_version "${tag#v}"; then
        current=${tag#v}
        has_tags=true
        if $has_origin; then source='origin 最新稳定标签'; else source='本地最新稳定标签'; fi
        break
    fi
done <<< "$tags"

printf '当前版本：%s（%s）\n' "$current" "$source"
commit=$(git rev-parse --verify 'HEAD^{commit}' 2>/dev/null) || commit=''
if $has_origin && [[ -n $commit ]]; then
    printf '将为当前提交 %.12s 创建标签并推送到 origin，触发 GitHub Actions 发布。\n' "$commit"
    if [[ -n $(git status --porcelain --untracked-files=normal) ]]; then
        printf '工作区有未提交的改动，本次发布仅包含上述提交的内容。\n'
    fi
else
    printf '首次发布前，请先提交启动器源码并配置其 Git 远端 origin。\n'
fi

IFS=. read -r major minor patch <<< "$current"
while true; do
    printf '\n1) 补丁版  %s\n2) 次版本  %s\n3) 主版本  %s\n4) 自定义版本\n0) 退出\n' \
        "$major.$minor.$((patch + 1))" "$major.$((minor + 1)).0" "$((major + 1)).0.0"
    if ! $has_tags; then printf '首次发布 %s：选 4，输入 %s。\n' "$current" "$current"; fi
    printf '请选择 [0–4]：'
    IFS= read -r choice || exit 0
    choice=${choice%$'\r'}
    case "$choice" in
        1) next="$major.$minor.$((patch + 1))" ;;
        2) next="$major.$((minor + 1)).0" ;;
        3) next="$((major + 1)).0.0" ;;
        4) printf '请输入版本号（例如 1.2.3）：'
           IFS= read -r next || exit 0
           next=${next%$'\r'}
           next=${next#v} ;;
        0) exit 0 ;;
        *) printf '请输入 0 到 4。\n'; continue ;;
    esac
    if ! valid_version "$next"; then
        printf '请输入三段数字，每段为 0 到 65534，不能带前导零。\n'
        continue
    fi
    IFS=. read -r a b c <<< "$next"
    if (( a > major || (a == major && b > minor) || (a == major && b == minor && c > patch) )); then break; fi
    if ! $has_tags && [[ $next == "$current" ]]; then break; fi
    printf '新版本必须高于 %s。\n' "$current"
done

$has_origin || fail '请在启动器仓库根目录配置 origin 后重试。'
[[ -n $commit ]] || fail '请先提交需要发布的源码。'
git cat-file -e "$commit:.github/workflows/release.yml" 2>/dev/null ||
    fail '选定提交中缺少 .github/workflows/release.yml。'
tag="v$next"
if git show-ref --verify --quiet "refs/tags/$tag"; then
    [[ $(git rev-parse "refs/tags/$tag^{commit}") == "$commit" ]] ||
        fail "本地标签 $tag 已指向其他提交。"
else
    git tag "$tag" "$commit"
fi
git push origin "refs/tags/$tag:refs/tags/$tag" ||
    fail "推送失败。本地标签 $tag 已保留，可修复网络或权限后重试。"
printf '已推送 %s。可在 GitHub 的 Actions → Publish Windows launcher 查看打包进度。\n' "$tag"
