#Requires -Version 5.1
param(
    [Parameter(Mandatory)][string]$InputDirectory,
    [string]$OutputPath = "Comparison.xlsx"
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression
$reports = @{}
foreach ($file in Get-ChildItem -LiteralPath $InputDirectory -File | Where-Object Extension -in '.json','.zip') {
    $archive = $null
    try {
        if ($file.Extension -eq '.zip') {
            $archive = [IO.Compression.ZipFile]::OpenRead($file.FullName)
            $entry = $archive.GetEntry('report.json')
            if (!$entry -or $entry.Length -gt 16777216) { throw 'Missing or oversized report' }
            $source = $entry.Open()
            $limit = $entry.Length
        } else {
            if ($file.Length -gt 16777216) { throw 'Oversized report' }
            $source = [IO.File]::Open($file.FullName,'Open','Read',([IO.FileShare]::Read -bor [IO.FileShare]::Delete))
            $limit = $source.Length
        }
        $reader = [IO.StreamReader]::new($source)
        try {
            $buffer = [char[]]::new([int]$limit + 1)
            $length = $reader.ReadBlock($buffer,0,$buffer.Length)
            if ($length -ge $buffer.Length) { throw 'Unexpected size' }
            $data = ConvertFrom-Json -InputObject ([string]::new($buffer,0,$length))
        } finally { $reader.Dispose() }
        $id = ([guid]$data.Id).ToString()
        $count = $data.Results.Count
        if ($data.Schema -ne 1 -or $id -eq [guid]::Empty.ToString() -or $count -lt 1 -or
            $count -gt 2000 -or $data.Scores.Count -gt $count -or !$data.Participant) { throw 'Invalid schema' }
        if ($reports.ContainsKey($id) -and $reports[$id].Count -ge $count) { continue }
        $rows = [Collections.Generic.List[object]]::new()
        foreach ($s in $data.Scores) {
            $n = [int]$s.Attempts
            $ok = [int]$s.Successful
            $fast = [int]$s.Fast
            if ($n -lt 1 -or $n -gt $count -or $ok -gt $n -or $fast -gt $ok -or $fast -lt 0) { throw 'Invalid counters' }
            $median = if ($null -ne $s.MedianMs) { [int]$s.MedianMs } else { '' }
            $rows.Add(@($id, [string]$data.Participant.Provider, [string]$data.Participant.City,
                [string]$data.Participant.Network, [string]$s.Group, [string]$s.Code, $n, $ok,
                [Math]::Round(100.0*$ok/$n,2), $fast, $median, [int]$data.Timeout, [int]$data.UdpPort,
                [string]$data.Complete, [string]$data.Version, [string]$data.Core))
        }
        $reports[$id] = @{ Count=$count; Rows=$rows }
    } catch { Write-Warning ("Skipped {0}" -f $file.Name) }
    finally { if ($archive) { $archive.Dispose() } }
}
if (!$reports.Count) { throw "No supported reports" }
$all = [Collections.Generic.List[object]]::new()
$all.Add(@('Series ID','Provider','City','Network','Group','Variant','Attempts','Success','Success %','Under 1s','Median ms','Timeout s','UDP port','Complete','App','Core'))
foreach ($id in $reports.Keys | Sort-Object) { $all.AddRange($reports[$id].Rows) }
if ($all.Count -gt 1048576) { throw 'Too many rows for Excel' }
# Only inline text and typed numbers, never formulas, links, macros or embedded participant files.
$sheetNS = 'http://schemas.openxmlformats.org/spreadsheetml/2006/main'
$relNS = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships'
$pkgNS = 'http://schemas.openxmlformats.org/package/2006/relationships'
$target = [IO.Path]::GetFullPath($OutputPath)
if ([IO.Path]::GetExtension($target) -ne '.xlsx') { throw 'Expected .xlsx extension' }
$zip = [IO.Compression.ZipFile]::Open($target,[IO.Compression.ZipArchiveMode]::Create)
function Write-WorkbookPart([string]$Name,[string]$Body) {
    $writer = [IO.StreamWriter]::new($zip.CreateEntry($Name).Open())
    try { $writer.Write($Body) } finally { $writer.Dispose() }
}
try {
    Write-WorkbookPart '[Content_Types].xml' '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>'
    Write-WorkbookPart '_rels/.rels' ('<Relationships xmlns="{0}"><Relationship Id="rId1" Type="{1}/officeDocument" Target="xl/workbook.xml"/></Relationships>' -f $pkgNS,$relNS)
    Write-WorkbookPart 'xl/workbook.xml' ('<workbook xmlns="{0}" xmlns:r="{1}"><sheets><sheet name="Comparison" sheetId="1" r:id="rId1"/></sheets></workbook>' -f $sheetNS,$relNS)
    Write-WorkbookPart 'xl/_rels/workbook.xml.rels' ('<Relationships xmlns="{0}"><Relationship Id="rId1" Type="{1}/worksheet" Target="worksheets/sheet1.xml"/></Relationships>' -f $pkgNS,$relNS)
    $out = [IO.StreamWriter]::new($zip.CreateEntry('xl/worksheets/sheet1.xml').Open())
    try {
        $out.Write(('<worksheet xmlns="{0}"><sheetViews><sheetView workbookViewId="0"><pane ySplit="1" topLeftCell="A2" state="frozen"/></sheetView></sheetViews><cols><col min="1" max="1" width="39" customWidth="1"/><col min="2" max="6" width="22" customWidth="1"/><col min="7" max="16" width="14" customWidth="1"/></cols><sheetData>' -f $sheetNS))
        foreach ($row in $all) {
            $out.Write('<row>')
            foreach ($value in $row) {
                if ($value -is [int] -or $value -is [double]) {
                    $out.Write('<c><v>'+ $value.ToString([Globalization.CultureInfo]::InvariantCulture) +'</v></c>')
                } else {
                    $v = ([string]$value) -replace '[\x00-\x1f\ufffe\uffff]',' '
                    if ($v.Length -gt 512) { $v = $v.Substring(0,512) }
                    $out.Write('<c t="inlineStr"><is><t>'+ [Security.SecurityElement]::Escape($v) +'</t></is></c>')
                }
            }
            $out.Write('</row>')
        }
        $out.Write('</sheetData><autoFilter ref="A1:P'+$all.Count+'"/></worksheet>')
    } finally { $out.Dispose() }
} finally { $zip.Dispose() }
Write-Host ("{0} series, {1} rows. {2}" -f $reports.Count,($all.Count-1),$target)
