# DupeFinder

Localizador de arquivos duplicados em C# / .NET 8. Compara por tamanho e depois
por SHA-256, mostra os grupos e pode remover as cópias extras. Sem pacotes
externos.

## Recursos

- Varre uma ou várias pastas, recursivamente.
- Agrupa por tamanho antes de hashear — só lê o que pode ser duplicado.
- Hash SHA-256 em streaming (buffer de 1 MB).
- Relatório legível ou JSON.
- Modo de remoção que mantém a primeira cópia de cada grupo.
- Códigos de saída para uso em scripts.
- Tolera arquivos sem permissão de leitura sem interromper a varredura.

## Requisitos

.NET SDK 8.0 ou superior.

## Rodar

```bash
dotnet run -- .
dotnet run -- C:\Fotos D:\Backup --min-size 1048576
dotnet run -- . --json
dotnet run -- . --delete --yes
```

Compilado:

```bash
dotnet build -c Release
dotnet run -c Release -- . --json
```

## Opções

| Opção | Descrição |
| --- | --- |
| `-m`, `--min-size <bytes>` | ignora arquivos menores (padrão: 1) |
| `-d`, `--delete` | remove cópias, mantendo a primeira de cada grupo |
| `-y`, `--yes` | não pede confirmação ao remover |
| `--json` | saída em JSON |
| `--include-hidden` | inclui arquivos ocultos |
| `-h`, `--help` | ajuda |

Sem pastas informadas, usa o diretório atual.

## Códigos de saída

| Código | Significado |
| --- | --- |
| `0` | nenhum duplicado, ou remoção concluída |
| `1` | duplicados encontrados, nada removido |
| `2` | erro de uso |

## Exemplo de saída

```
  DupeFinder
  ─────────────────────────────────────────────

  #1  16 B  ×3
    [manter   ] C:\Fotos\a\one.txt
    [duplicado] C:\Fotos\b\one-copy.txt
    [duplicado] C:\Fotos\b\one-other.txt

  ─────────────────────────────────────────────
  2 grupo(s) · 3 cópia(s) · 48 B recuperáveis
  6 arquivo(s) varridos em 0.04s
```

JSON:

```json
{
  "scanned": 6,
  "groups": 2,
  "redundant": 3,
  "wasted_bytes": 48,
  "elapsed_ms": 34,
  "duplicates": [
    {
      "size": 16,
      "hash": "AF1C9268...",
      "paths": ["C:\\Fotos\\a\\one.txt", "C:\\Fotos\\b\\one-copy.txt"]
    }
  ]
}
```

## Como funciona

1. Percorre as pastas com `EnumerationOptions` (ignora inacessíveis).
2. Agrupa por tamanho. Tamanho único não pode ter duplicado — sai da conta.
3. Hasheia só os candidatos, com `SHA256` em streaming.
4. Agrupa por hash e ordena os grupos do maior para o menor.
5. Em `--delete`, mantém `Paths[0]` e remove o resto; falhas individuais são
   reportadas sem abortar.

## Estrutura

```
dupefinder/
├── DupeFinder.csproj
├── Program.cs
└── README.md
```

## Licença

MIT.
