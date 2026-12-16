#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")/.."
site=/etc/nginx/conf.d/prophone-stand.conf
proxy=/etc/nginx/proxy-prophone.conf
webroot=/var/www/prophone/client/build

release_frontend_port() {
    local listeners pid name attempt
    local -a targets=()
    listeners=$(sudo ss -H -ltnp 'sport = :4173')
    [[ -n "$listeners" ]] || return 0

    while read -r pid; do
        name=$(sudo cat "/proc/$pid/comm")
        if [[ "$name" == nginx ]]; then
            continue
        fi

        if [[ "$name" != node || $(sudo readlink -f "/proc/$pid/cwd") != "$(realpath client)" ]]; then
            echo "Порт 4173 занят сторонним процессом $name (PID $pid). Запуск прерван." >&2
            return 1
        fi
        targets+=("$pid")
    done < <(grep -oE 'pid=[0-9]+' <<< "$listeners" | cut -d= -f2 | sort -u)

    if (( ${#targets[@]} == 0 )); then
        [[ "$listeners" == *'"nginx"'* ]] && return 0
        echo 'Не удалось определить владельца порта 4173.' >&2
        return 1
    fi

    echo "Останавливаю прежний фронтенд на порту 4173 (PID ${targets[*]})"
    sudo kill -TERM -- "${targets[@]}"
    for attempt in {1..50}; do
        listeners=$(ss -H -ltn 'sport = :4173')
        [[ -z "$listeners" ]] && return 0
        sleep 0.2
    done

    echo 'Порт 4173 не освободился за 10 секунд.' >&2
    return 1
}

if [[ -s "${NVM_DIR:-$HOME/.nvm}/nvm.sh" ]]; then
    source "${NVM_DIR:-$HOME/.nvm}/nvm.sh" --no-use
    nvm use 22
fi

docker compose config --quiet
sudo -v
(
    cd client
    npm ci
    VITE_API_URL=/api npm run build
    test -s build/index.html
)

sudo systemctl enable --now docker
docker compose up -d --build --wait --wait-timeout 180 db api

# При ошибке проверки nginx возвращаем предыдущие файлы конфигурации.
backup=$(mktemp -d)
trap 'rm -rf -- "$backup"' EXIT
for file in "$site" "$proxy"; do
    if [[ -f "$file" ]]; then
        cp "$file" "$backup/"
    fi
done

restore_config() {
    for file in "$site" "$proxy"; do
        if [[ -f "$backup/${file##*/}" ]]; then
            sudo install -m 644 "$backup/${file##*/}" "$file"
        else
            sudo rm -f -- "$file"
        fi
    done
}

trap restore_config ERR
sudo install -m 644 deploy/proxy-prophone.conf "$proxy"
sudo install -m 644 deploy/nginx-prophone.conf "$site"
sudo nginx -t
sudo install -d -m 755 "$webroot"
sudo rsync -rlt --delay-updates --chmod=D755,F644 client/build/ "$webroot/"
release_frontend_port
sudo systemctl enable --now nginx
sudo systemctl reload nginx
trap - ERR

for path in / /api/services; do
    curl -fsS --retry 4 --retry-connrefused --retry-delay 1 --max-time 10 \
        -o /dev/null "http://127.0.0.1:4173$path"
done
docker compose ps
echo 'Сайт и API доступны на порту 4173.'
