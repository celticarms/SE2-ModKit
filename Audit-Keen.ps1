# Read metadata only. A reference is a lead for manual review, not proof of public support.
param([Parameter(Mandatory)][string]$GameDir,
      [string]$Native="$PSScriptRoot/Native/bin/Release/net9.0/SE2ML.Native.dll")
$ErrorActionPreference='Stop'
function Read-KeenMetadata([string]$Path,[bool]$References) {
    $stream=[IO.File]::OpenRead((Resolve-Path -LiteralPath $Path).Path)
    try {
        $pe=[Reflection.PortableExecutable.PEReader]::new($stream)
        try {
            $reader=[Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
            if($References){
                foreach($handle in $reader.TypeReferences){
                    $type=$reader.GetTypeReference($handle)
                    $reader.GetString($type.Namespace)+'.'+$reader.GetString($type.Name)
                }
            }else{
                foreach($handle in $reader.TypeDefinitions){
                    $type=$reader.GetTypeDefinition($handle)
                    if(($type.Attributes -band [Reflection.TypeAttributes]::VisibilityMask) -ne [Reflection.TypeAttributes]::Public){continue}
                    $ns=$reader.GetString($type.Namespace)
                    $name=$reader.GetString($type.Name)
                    if($ns -notlike 'Keen.Game2.*' -or $name -notmatch 'Component$|System$|Service$|Manager$|Definition$'){continue}
                    [pscustomobject]@{
                        Assembly=[IO.Path]::GetFileNameWithoutExtension($Path)
                        Namespace=$ns
                        Type=$name
                        DirectReference=$seen.Contains("$ns.$name")
                    }
                }
            }
        }finally{$pe.Dispose()}
    }finally{$stream.Dispose()}
}
$seen=[Collections.Generic.HashSet[string]]::new([string[]](Read-KeenMetadata $Native $true))
foreach($assembly in 'Game2.Simulation','Game2.Client','Game2.Game'){
    Read-KeenMetadata (Join-Path $GameDir "$assembly.dll") $false
}
