#pragma once
#include "RAM2Flash.h"
namespace r1 {
constexpr uint32_t kSize=54336,kCRC=0x05AEF19Fu,kReadMagic=0x31444252u;
constexpr uint32_t kPrefixCRC[]={0x154803CCu,0xF140FE1Bu,0xBE1A4C2Eu,0xBF9F86A6u,0x0CB9F08Bu,0x53874CFFu,0x0C7E4414u,0x35D3C322u,0x9967B7A6u,0xC63D1407u,0x36066DA2u,0x9EE30433u,0x96B2E72Eu,0xB981AF7Bu,0xBF19ED31u,0xC4DA4AE9u,0xF74D5FD8u,0x1563DDF5u,0x4F6CFA4Au,0x2E798895u,0xAE76FC49u,0x3B3C016Bu,0x0B59A8D9u,0xA6CE6071u,0x3F6317DCu,0x1C249C18u,0xD7BD1F17u,0xD746F91Cu,0x775F6A24u,0x5B188364u,0xBB7CBCC3u,0x477E1658u,0xCED76AA8u,0xF91B2EA5u,0xF37FC430u,0x9DE1D059u,0x87A942C9u,0x49EA7969u,0x18C65AB6u,0x2FB0A54Bu,0x3C7FA91Du,0xEACDB33Au,0x9B18364Eu,0xA491753Du,0x0B820862u,0x9266C8BFu,0x95D515A0u,0x60F39752u,0x0AE4116Cu,0xBD97BFCAu,0x3E248404u,0xA462BEAEu,0xA598992Eu,0x4A56D1A9u,0xAB80CC82u};
inline bool known(uint32_t crc){if(crc==f7::kFixtureCRC)return true;for(auto c:kPrefixCRC)if(c==crc)return true;return false;}
inline bool authorize(uint32_t size,uint32_t crc,uint32_t prior,uint32_t live,uint32_t protectedExpected,uint32_t protectedLive,uint32_t mode){
 return size==kSize&&crc==kCRC&&prior==live&&known(live)&&protectedExpected==protectedLive&&mode>=1&&mode<=2&&(live!=kPrefixCRC[54]||mode==2);
}
constexpr unsigned kReadBytes=1044;
}
