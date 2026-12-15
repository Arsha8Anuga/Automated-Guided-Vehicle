ENTRY(reset_handler)

MEMORY {
    FLASH (rx) : ORIGIN = image_origin, LENGTH = image_capacity
    RAM (rwx)  : ORIGIN = 0x20000000, LENGTH = 96K
}

__stack_top = ORIGIN(RAM) + LENGTH(RAM);
SECTIONS {
    .isr_vector : { KEEP(*(.isr_vector)) } > FLASH
    .text : { *(.text*) *(.rodata*) } > FLASH
    .data : {
        . = ALIGN(4);
        __data_start = .;
        *(.ramcode*) *(.data*)
        . = ALIGN(4);
        __data_end = .;
    } > RAM AT > FLASH
    __data_load = LOADADDR(.data);
    .bss (NOLOAD) : {
        . = ALIGN(4);
        __bss_start = .;
        *(.bss*) *(COMMON)
        . = ALIGN(4);
        __bss_end = .;
    } > RAM
    /DISCARD/ : { *(.ARM.exidx*) *(.ARM.extab*) *(.note*) }
}
ASSERT(__bss_end <= __stack_top - 1024, "RAM less than 1 KiB available for stack")
