ENTRY(reset_handler)

MEMORY {
    SRAM (rwx) : ORIGIN = 0x20000000, LENGTH = 64K
}

__stack_top = ORIGIN(SRAM) + LENGTH(SRAM);
SECTIONS {
    .isr_vector : { KEEP(*(.isr_vector)) } > SRAM
    .text : { *(.text*) *(.rodata*) } > SRAM
    .data : {
        . = ALIGN(4);
        __data_start = .;
        *(.data*)
        . = ALIGN(4);
        __data_end = .;
    } > SRAM
    __data_load = LOADADDR(.data);
    .bss (NOLOAD) : {
        . = ALIGN(4);
        __bss_start = .;
        *(.bss*) *(COMMON)
        . = ALIGN(4);
        __bss_end = .;
    } > SRAM
    /DISCARD/ : { *(.ARM.exidx*) *(.ARM.extab*) *(.note*) }
}
ASSERT(SIZEOF(.isr_vector) == 512, "Expected complete vector table")
ASSERT(__bss_end <= __stack_top - 4096, "Probe stack must have at least 4 KiB")
